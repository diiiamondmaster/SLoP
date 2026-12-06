using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core;
using SLoP.Core.Ai;
using Xunit;

namespace SLoP.Tests;

/// <summary>v7.0: the built-in llama.cpp engine - pinned manifests, hash-checked
/// downloads, the forced JSON schemas and the A/B vision mapping. No test here
/// needs the network or a real model.</summary>
public class V70AiEngineTests
{
    [Fact]
    public void RuntimeManifest_PinsCpuBuilds()
    {
        var win = AiModelManifest.RuntimeAssetFor(isWindows: true, isArm64: false);
        var linux = AiModelManifest.RuntimeAssetFor(isWindows: false, isArm64: false);
        Assert.NotNull(win);
        Assert.NotNull(linux);
        Assert.Equal("llama-b13034-bin-win-cpu-x64.zip", win!.FileName);
        Assert.Equal("llama-b13034-bin-ubuntu-x64.tar.gz", linux!.FileName);
        Assert.False(win.IsTarGz);
        Assert.True(linux.IsTarGz);
        Assert.Null(AiModelManifest.RuntimeAssetFor(isWindows: true, isArm64: true));
    }

    [Fact]
    public void EveryPinnedHash_IsASha256()
    {
        foreach (var a in new[] { AiModelManifest.TextModel, AiModelManifest.VisionModel, AiModelManifest.VisionProjector })
            Assert.Matches("^[0-9a-f]{64}$", a.Sha256);
        Assert.Matches("^[0-9a-f]{64}$", AiModelManifest.WindowsX64.Sha256);
        Assert.Matches("^[0-9a-f]{64}$", AiModelManifest.LinuxX64.Sha256);
    }

    [Fact]
    public void Schemas_AreValidJson()
    {
        using var verdict = JsonDocument.Parse(AiModelManifest.VerdictSchema);
        Assert.Equal("object", verdict.RootElement.GetProperty("type").GetString());
        Assert.True(verdict.RootElement.GetProperty("required").GetArrayLength() == 4);

        using var choice = JsonDocument.Parse(AiModelManifest.ChoiceSchema);
        var values = choice.RootElement.GetProperty("properties").GetProperty("choice").GetProperty("enum");
        Assert.Equal("A", values[0].GetString());
        Assert.Equal("B", values[1].GetString());
    }

    [Fact]
    public void MissingModels_AreReportedNotDownloaded()
    {
        var dir = Path.Combine(Path.GetTempPath(), "slop-ai-" + Guid.NewGuid().ToString("N"));
        var settings = new AppSettings { AiReviewEnabled = true };
        using var engine = new AiEngine(() => settings, dir);

        Assert.False(engine.ModelsDownloaded);
        Assert.False(engine.VisionDownloaded);
        Assert.Equal(AiEngineState.NotDownloaded, engine.State);
        Assert.Contains("not downloaded", engine.StatusText);
        Assert.DoesNotContain("Running", engine.StatusText);
    }

    [Fact]
    public void Choice_MapsToPlaceholder()
    {
        Assert.False(AiEngine.ChoiceToPlaceholder("A"));
        Assert.False(AiEngine.ChoiceToPlaceholder(" a "));
        Assert.True(AiEngine.ChoiceToPlaceholder("B"));
        Assert.Null(AiEngine.ChoiceToPlaceholder(""));
        Assert.Null(AiEngine.ChoiceToPlaceholder(null));
        Assert.Null(AiEngine.ChoiceToPlaceholder("C"));
    }

    [Fact]
    public async Task BuiltIn_WithoutEngine_SkipsQuietly()
    {
        var settings = new AppSettings { AiReviewEnabled = true, AiUseBundled = true };
        using var db = new Db(Path.Combine(Path.GetTempPath(), "slop-ai-" + Guid.NewGuid().ToString("N") + ".db"));
        using var ai = new AiReviewer(() => settings, db, engine: null);
        var verdict = await ai.ReviewAsync("v70|1|0", "RTX 3080", "RTX 3080", "", null);
        Assert.Null(verdict);
        Assert.Equal(0, ai.CallsThisSession);
    }

    [Fact]
    public async Task Downloader_Writes_AVerifiedFile()
    {
        var bytes = Encoding.UTF8.GetBytes("hello world");
        using var server = new FileServer(bytes);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var asset = new AiAsset("ok", server.Url + "/file", "file.bin", bytes.Length, hash);
        var dir = Path.Combine(Path.GetTempPath(), "slop-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, "file.bin");

        await AiDownloader.DownloadFileAsync(asset, dest, null, CancellationToken.None);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(dest));
        Assert.False(File.Exists(dest + ".part"));
    }

    [Fact]
    public async Task Downloader_Rejects_AHashMismatch_AndLeavesNoPartial()
    {
        using var server = new FileServer(Encoding.UTF8.GetBytes("hello world"));
        var asset = new AiAsset("bad", server.Url + "/file", "file.bin", 11, new string('0', 64));
        var dir = Path.Combine(Path.GetTempPath(), "slop-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, "file.bin");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AiDownloader.DownloadFileAsync(asset, dest, null, CancellationToken.None));

        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".part"));
    }

    [Fact]
    public async Task Downloader_Skips_AnAlreadyCompleteFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "slop-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, "file.bin");
        var bytes = Encoding.UTF8.GetBytes("hello world");
        await File.WriteAllBytesAsync(dest, bytes);
        var hash = await AiDownloader.Sha256Async(dest, CancellationToken.None);
        var asset = new AiAsset("ok", "http://127.0.0.1:1/never", "file.bin", bytes.Length, hash);

        await AiDownloader.DownloadFileAsync(asset, dest, null, CancellationToken.None);
        Assert.Equal(bytes.Length, new FileInfo(dest).Length);
    }

    private sealed class FileServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly byte[] _bytes;
        public string Url { get; }
        public int Hits { get; private set; }

        public FileServer(byte[] bytes)
        {
            _bytes = bytes;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (_listener.IsListening)
                    {
                        var ctx = await _listener.GetContextAsync();
                        Hits++;
                        ctx.Response.ContentType = "application/octet-stream";
                        ctx.Response.ContentLength64 = _bytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(_bytes);
                        ctx.Response.Close();
                    }
                }
                catch { /* stopped */ }
            });
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
        }
    }
}
