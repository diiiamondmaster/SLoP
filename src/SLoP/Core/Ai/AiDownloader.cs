using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Ai;

/// <summary>One progress tick from the model downloader.</summary>
public sealed record AiDownloadProgress(
    string Label,
    long Received,
    long Total,
    double Fraction,
    bool Done);

/// <summary>
/// v7.0: resumable, hash-verified downloads for the built-in AI stack. Every
/// file is fetched to a .part file with an HTTP Range request, checked against
/// its pinned SHA-256, then moved into place - a interrupted or tampered
/// download is deleted and retried, never used.
/// </summary>
public static class AiDownloader
{
    private const int BufferSize = 81920;

    public static Task DownloadFileAsync(
        AiRuntimeAsset asset,
        string destination,
        IProgress<AiDownloadProgress>? progress,
        CancellationToken ct) => DownloadFileAsync(
        new AiAsset(asset.Name, asset.Url, asset.FileName, asset.Bytes, asset.Sha256),
        destination, progress, ct);

    public static async Task DownloadFileAsync(
        AiAsset asset,
        string destination,
        IProgress<AiDownloadProgress>? progress,
        CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (File.Exists(destination) && new FileInfo(destination).Length == asset.Bytes)
        {
            progress?.Report(new AiDownloadProgress(asset.Name, asset.Bytes, asset.Bytes, 1, true));
            return;
        }

        var part = destination + ".part";
        long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (existing > asset.Bytes)
        {
            File.Delete(part);
            existing = 0;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SLoP/7.0 (+https://github.com/diiiamondmaster/SLoP)");

        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        if (existing > 0)
            request.Headers.Range = new RangeHeaderValue(existing, null);

        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (existing > 0 && response.StatusCode == HttpStatusCode.OK)
        {
            // The server ignored the Range header - start over rather than
            // appending a whole file to the tail of a partial one.
            File.Delete(part);
            existing = 0;
        }
        else if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} while downloading {asset.Name}.");
        }

        var contentLength = response.Content.Headers.ContentLength;
        long total = contentLength is > 0 ? existing + contentLength.Value : asset.Bytes;

        await using (var src = await response.Content.ReadAsStreamAsync(ct))
        await using (var dst = new FileStream(
            part,
            existing > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            useAsync: true))
        {
            var buffer = new byte[BufferSize];
            long received = existing;
            long lastReport = 0;
            var lastReportAt = DateTime.UtcNow;
            int read;
            while ((read = await src.ReadAsync(buffer.AsMemory(0, BufferSize), ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;

                var now = DateTime.UtcNow;
                if (received - lastReport >= 1024 * 1024 || (now - lastReportAt).TotalMilliseconds > 250)
                {
                    lastReport = received;
                    lastReportAt = now;
                    progress?.Report(new AiDownloadProgress(
                        asset.Name, received, total,
                        total > 0 ? (double)received / total : 0, false));
                }
            }
        }

        var actual = new FileInfo(part).Length;
        if (actual != asset.Bytes)
        {
            File.Delete(part);
            throw new InvalidDataException(
                $"{asset.Name}: expected {asset.Bytes:N0} bytes, received {actual:N0}.");
        }

        var hash = await Sha256Async(part, ct);
        if (!string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(part);
            throw new InvalidDataException(
                $"{asset.Name}: SHA-256 mismatch (expected {asset.Sha256[..16]}..., got {hash[..16]}...).");
        }

        File.Move(part, destination, overwrite: true);
        progress?.Report(new AiDownloadProgress(asset.Name, asset.Bytes, asset.Bytes, 1, true));
    }

    /// <summary>Extracts only the server binary and its shared libraries from a
    /// llama.cpp release archive (the full archive carries ~60 tools we never
    /// run). Flattens the archive's single top-level folder. Writes a .ok
    /// marker only after every file landed.</summary>
    public static async Task ExtractRuntimeAsync(
        string archive,
        string destination,
        bool isTarGz,
        CancellationToken ct)
    {
        Directory.CreateDirectory(destination);

        if (isTarGz)
        {
            // The Linux archive carries versioned symlinks (libllama.so ->
            // libllama.so.1 -> libllama.so.1.1.1). TarEntry.ExtractToFile cannot
            // create symlinks, and the sandbox may forbid them outright, so the
            // links are resolved to the real file and copied instead.
            var links = new Dictionary<string, string>(StringComparer.Ordinal);
            await using var fs = File.OpenRead(archive);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var tar = new System.Formats.Tar.TarReader(gz);
            while (tar.GetNextEntry() is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry.Name);
                if (name.Length == 0 || !IsRuntimeFile(name, isTarGz)) continue;
                if (entry.EntryType is System.Formats.Tar.TarEntryType.SymbolicLink
                                 or System.Formats.Tar.TarEntryType.HardLink)
                {
                    links[name] = entry.LinkName;
                    continue;
                }
                entry.ExtractToFile(Path.Combine(destination, name), overwrite: true);
            }

            foreach (var link in links)
            {
                var target = link.Value;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                while (links.TryGetValue(target, out var next) && seen.Add(target))
                    target = next;
                var source = Path.Combine(destination, Path.GetFileName(target));
                var dest = Path.Combine(destination, link.Key);
                if (File.Exists(source))
                {
                    File.Copy(source, dest, overwrite: true);
                }
                else
                {
                    try { File.CreateSymbolicLink(dest, link.Value); }
                    catch { /* the real file may be missing; the server will report it */ }
                }
            }
        }
        else
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry.FullName);
                if (name.Length == 0 || !IsRuntimeFile(name, isTarGz)) continue;
                entry.ExtractToFile(Path.Combine(destination, name), overwrite: true);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            foreach (var file in Directory.GetFiles(destination))
            {
                try
                {
                    File.SetUnixFileMode(file,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch { /* best effort */ }
            }
        }

        await File.WriteAllTextAsync(
            Path.Combine(destination, ".ok"),
            AiModelManifest.LlamaTag + Environment.NewLine +
            AiModelManifest.RuntimeAssetForCurrentPlatform().Sha256 + Environment.NewLine,
            ct);
    }

    private static bool IsRuntimeFile(string name, bool isTarGz)
    {
        if (!isTarGz)
            return name.Equals("llama-server.exe", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        return name.Equals("llama-server", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("lib", StringComparison.OrdinalIgnoreCase)
                && name.Contains(".so", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
