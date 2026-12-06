using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core;

/// <summary>
/// v6.4: a small on-disk + in-memory cache for eBay listing thumbnails.
/// - the lists show what a listing actually looks like (the owner's ask);
/// - the optional AI image check sends the cached bytes to the vision model.
///
/// Thumbnails are display-only evidence: a missing or placeholder image (the
/// rhino-seller lesson - big sellers leave stock art up for days) is NEVER a
/// filter signal. Every failure here returns null and the UI shows nothing.
///
/// Resource discipline for the old-CPU server: one shared HttpClient, a bounded
/// in-memory map (500 images), a bounded disk folder (pruned by age), and a
/// per-call timeout. eBay's search thumbnails are ~5-15 KB each, so a full
/// details drawer costs less than one web page.
/// </summary>
public sealed class ThumbnailCache : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly string _dir;
    private readonly ConcurrentDictionary<string, byte[]?> _memory = new();
    private readonly SemaphoreSlim _diskGate = new(1, 1);

    public ThumbnailCache(string cacheDir)
    {
        _dir = cacheDir;
        try { Directory.CreateDirectory(_dir); } catch { }
    }

    public static string DefaultDir(string appDataDir) =>
        Path.Combine(appDataDir, "thumb-cache");

    /// <summary>The cached image bytes for a URL (null = unavailable). Failures are
    /// remembered so a dead URL is not retried on every refresh.</summary>
    public async Task<byte[]?> GetBytesAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (_memory.TryGetValue(url, out var cached)) return cached;

        var path = Path.Combine(_dir, FileName(url));
        try
        {
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-14))
            {
                var bytes = await File.ReadAllBytesAsync(path, ct);
                Remember(url, bytes);
                return bytes;
            }
        }
        catch { /* unreadable cache entry - fall through to a download */ }

        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) { Remember(url, null); return null; }
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length is < 64 or > 1_500_000) { Remember(url, null); return null; }
            Remember(url, bytes);
            // Persist off the hot path (and never let a cache write break anything).
            _ = Task.Run(async () =>
            {
                await _diskGate.WaitAsync();
                try
                {
                    await File.WriteAllBytesAsync(path, bytes);
                    PruneDisk();
                }
                catch { }
                finally { _diskGate.Release(); }
            }, CancellationToken.None);
            return bytes;
        }
        catch { Remember(url, null); return null; }
    }

    private void Remember(string url, byte[]? bytes)
    {
        if (_memory.Count > 500)
            _memory.Clear();               // cheap, bounded, self-healing
        _memory[url] = bytes;
    }

    private void PruneDisk()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-14);
            foreach (var f in Directory.GetFiles(_dir))
                if (File.GetLastWriteTimeUtc(f) < cutoff)
                    try { File.Delete(f); } catch { }
        }
        catch { }
    }

    private static string FileName(string url)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24];
        return hash + ".img";
    }

    public void Dispose() => _http.Dispose();
}
