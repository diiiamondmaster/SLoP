using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

/// <summary>v7.0/v7.1: the built-in llama.cpp engine - pinned manifests, the
/// selectable model options, hash-checked downloads, the forced JSON schemas,
/// the exact llama-server command line and the A/B vision mapping. No test here
/// needs the network or a real model.</summary>
public class V70AiEngineTests
{
    // ---------------- pinned manifest ----------------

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
    public void TextModelOptions_ArePinnedAndDistinct()
    {
        Assert.True(AiModelManifest.TextModels.Count >= 2, "the picker needs at least two options");
        foreach (var m in AiModelManifest.TextModels)
        {
            Assert.Matches("^[a-z0-9][a-z0-9.-]*$", m.Id);
            Assert.Matches("^[0-9a-f]{64}$", m.Sha256);
            Assert.StartsWith("https://", m.Url);
            Assert.EndsWith(".gguf", m.FileName);
            Assert.True(m.Bytes > 100_000_000);
            Assert.True(m.Note.Length > 0 && m.Note.Length < 140);
        }
        Assert.Equal(AiModelManifest.TextModels.Count, AiModelManifest.TextModels.Select(m => m.Id).Distinct().Count());
        Assert.Equal(AiModelManifest.TextModels.Count, AiModelManifest.TextModels.Select(m => m.FileName).Distinct().Count());
        // The default is the recommended model: the first entry.
        Assert.Equal(AiModelManifest.TextModels[0].Id, AiModelManifest.DefaultTextModel.Id);
    }

    [Fact]
    public void VisionOptions_ArePinned()
    {
        Assert.NotEmpty(AiModelManifest.VisionModels);
        foreach (var v in AiModelManifest.VisionModels)
        {
            Assert.Matches("^[0-9a-f]{64}$", v.Model.Sha256);
            Assert.Matches("^[0-9a-f]{64}$", v.Projector.Sha256);
            Assert.EndsWith(".gguf", v.Model.FileName);
            Assert.EndsWith(".gguf", v.Projector.FileName);
            Assert.StartsWith("mmproj", v.Projector.FileName);
        }
        Assert.Equal(AiModelManifest.VisionModels.Count,
            AiModelManifest.VisionModels.Select(v => v.Id).Distinct().Count());
    }

    [Fact]
    public void ModelFor_FallsBackToTheDefault()
    {
        Assert.Equal(AiModelManifest.DefaultTextModel.Id, AiModelManifest.TextModelFor(null).Id);
        Assert.Equal(AiModelManifest.DefaultTextModel.Id, AiModelManifest.TextModelFor("").Id);
        Assert.Equal(AiModelManifest.DefaultTextModel.Id, AiModelManifest.TextModelFor("does-not-exist").Id);
        Assert.Equal(AiModelManifest.TextModels[1].Id, AiModelManifest.TextModelFor(AiModelManifest.TextModels[1].Id).Id);
        Assert.Equal(AiModelManifest.DefaultVisionModel.Id, AiModelManifest.VisionModelFor("nope").Id);
    }

    [Fact]
    public void EveryPinnedHash_IsASha256()
    {
        foreach (var m in AiModelManifest.TextModels)
            Assert.Matches("^[0-9a-f]{64}$", m.Sha256);
        foreach (var v in AiModelManifest.VisionModels)
        {
            Assert.Matches("^[0-9a-f]{64}$", v.Model.Sha256);
            Assert.Matches("^[0-9a-f]{64}$", v.Projector.Sha256);
        }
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

    // ---------------- engine selection ----------------

    [Fact]
    public void Engine_PathsFollowTheSelectedModel()
    {
        var dir = Path.Combine(Path.GetTempPath(), "slop-ai-" + Guid.NewGuid().ToString("N"));
        var second = AiModelManifest.TextModels.Skip(1).First();
        var settings = new AppSettings
        {
            AiReviewEnabled = true,
            AiUseBundled = true,
            AiTextModelId = second.Id,
            AiVisionModelId = AiModelManifest.DefaultVisionModel.Id,
        };
        using var engine = new AiEngine(() => settings, dir);

        Assert.EndsWith(second.FileName, engine.TextModelPath);
        Assert.Equal(second.Name, engine.TextModelName);
        Assert.False(engine.ModelsDownloaded);
        Assert.False(engine.VisionDownloaded);
        Assert.Equal(AiEngineState.NotDownloaded, engine.State);
        Assert.Contains("not downloaded", engine.StatusText);
        Assert.DoesNotContain("Running", engine.StatusText);

        settings.AiTextModelId = AiModelManifest.DefaultTextModel.Id;
        Assert.EndsWith(AiModelManifest.DefaultTextModel.FileName, engine.TextModelPath);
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
        var verdict = await ai.ReviewAsync("v71|1|0", "RTX 3080", "RTX 3080", "", null);
        Assert.Null(verdict);
        Assert.Equal(0, ai.CallsThisSession);
    }

    // ---------------- llama-server command line ----------------

    private static int Idx(IReadOnlyList<string> args, string flag)
    {
        for (var i = 0; i < args.Count; i++)
            if (args[i] == flag) return i;
        return -1;
    }

    [Fact]
    public void ServerArguments_PinLocalhostGrammarAndKey()
    {
        var args = LlamaServerProcess.BuildArguments(
            "/m/model.gguf", null, "/schema.json", 1234, 2048, 4, "key1", disableThinking: false);
        Assert.Equal("-m", args[0]);
        Assert.Equal("/m/model.gguf", args[1]);
        Assert.Contains("--host", args);
        Assert.Equal("127.0.0.1", args[Idx(args, "--host") + 1]);
        Assert.Equal("1234", args[Idx(args, "--port") + 1]);
        Assert.Equal("key1", args[Idx(args, "--api-key") + 1]);
        Assert.Equal("/schema.json", args[Idx(args, "-jf") + 1]);
        Assert.Contains("--no-webui", args);
        Assert.Contains("--no-slots", args);
        Assert.DoesNotContain("--reasoning", args);
        Assert.DoesNotContain("--mmproj", args);
    }

    [Fact]
    public void ServerArguments_AddMmprojAndDisableThinking()
    {
        var args = LlamaServerProcess.BuildArguments(
            "/m/model.gguf", "/m/mmproj.gguf", "/schema.json", 1234, 2048, 4, "key1", disableThinking: true);
        Assert.Equal("/m/mmproj.gguf", args[Idx(args, "--mmproj") + 1]);
        var i = Idx(args, "--reasoning");
        Assert.True(i >= 0);
        Assert.Equal("off", args[i + 1]);
    }

    // ---------------- downloader ----------------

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
