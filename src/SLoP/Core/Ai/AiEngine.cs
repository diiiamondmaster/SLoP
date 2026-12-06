using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Ai;

public enum AiEngineState
{
    NotDownloaded,
    Downloading,
    Ready,
    Error,
}

/// <summary>
/// v7.0: the built-in local-AI engine. It owns the llama.cpp runtime, the two
/// pinned GGUF models and the two localhost llama-server processes (text and
/// vision). Everything is UI-agnostic - a future Linux/web build can construct
/// this class with the same settings and call the same HTTP endpoints.
///
/// Lifecycle: download once (Settings button or automatically on first enable),
/// then start the text server when AI review is enabled; the vision server is
/// only started when the image check is on. Both are killed on shutdown.
/// </summary>
public sealed class AiEngine : IDisposable
{
    private readonly Func<AppSettings> _settings;
    private readonly string _root;
    private readonly object _gate = new();
    private LlamaServerProcess? _text;
    private LlamaServerProcess? _vision;
    private AiEngineState _state = AiEngineState.NotDownloaded;
    private string _error = "";
    private bool _disposed;

    public AiEngine(Func<AppSettings> settings, string? rootDir = null)
    {
        _settings = settings;
        _root = string.IsNullOrWhiteSpace(rootDir)
            ? Environment.GetEnvironmentVariable("SLOP_AI_DIR")
              ?? Path.Combine(AppSettings.SettingsDir, "ai")
            : rootDir!;
    }

    public string RootDir => _root;
    public string RuntimeDir => Path.Combine(_root, "runtime", AiModelManifest.LlamaTag);
    public string ModelDir => Path.Combine(_root, "models");
    public string LogDir => Path.Combine(_root, "logs");
    public string TextModelPath => Path.Combine(ModelDir, AiModelManifest.TextModelFile);
    public string VisionModelPath => Path.Combine(ModelDir, AiModelManifest.VisionModelFile);
    public string VisionProjectorPath => Path.Combine(ModelDir, AiModelManifest.VisionProjectorFile);
    public string RuntimeExe => Path.Combine(RuntimeDir,
        OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
    private string RuntimeOk => Path.Combine(RuntimeDir, ".ok");
    public string TextSchemaPath => Path.Combine(_root, "verdict.schema.json");
    public string ChoiceSchemaPath => Path.Combine(_root, "choice.schema.json");

    public AiEngineState State => _state;
    public string Error => _error;

    public bool RuntimePresent => File.Exists(RuntimeExe) && File.Exists(RuntimeOk);

    public bool ModelsDownloaded =>
        RuntimePresent &&
        File.Exists(TextModelPath) &&
        new FileInfo(TextModelPath).Length == AiModelManifest.TextModel.Bytes;

    public bool VisionDownloaded =>
        File.Exists(VisionModelPath) &&
        new FileInfo(VisionModelPath).Length == AiModelManifest.VisionModel.Bytes &&
        File.Exists(VisionProjectorPath) &&
        new FileInfo(VisionProjectorPath).Length == AiModelManifest.VisionProjector.Bytes;

    public bool IsReady => _text is { IsRunning: true };
    public bool IsVisionReady => _vision is { IsRunning: true };
    public string TextEndpoint => _text?.Endpoint ?? "";
    public string VisionEndpoint => _vision?.Endpoint ?? "";
    public string? TextApiKey => _text?.ApiKey;
    public string? VisionApiKey => _vision?.ApiKey;

    public string StatusText
    {
        get
        {
            var s = _settings();
            if (_state == AiEngineState.Downloading) return "Downloading AI models...";
            if (!s.AiReviewEnabled) return "AI review is switched off.";
            if (_state == AiEngineState.Error) return "AI error: " + _error;
            if (!ModelsDownloaded)
                return $"Models not downloaded. Text {Mb(AiModelManifest.TextBytes)} MB, " +
                       $"vision {Mb(AiModelManifest.VisionBytes)} MB (optional).";
            if (!IsReady) return "Models downloaded - the local server starts on the next scan.";
            if (s.AiImageCheckEnabled && !IsVisionReady)
                return "Text model running; the vision model is still starting (or failed).";
            return s.AiImageCheckEnabled && IsVisionReady
                ? "Running: text + vision models ready."
                : "Running: text model ready (image check off).";
        }
    }

    /// <summary>Downloads the runtime and the text model, plus the vision pair
    /// when the image check is enabled. Existing complete files are skipped.</summary>
    public async Task DownloadAsync(
        bool includeVision,
        IProgress<AiDownloadProgress>? progress,
        CancellationToken ct)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_state == AiEngineState.Downloading) return;
            _state = AiEngineState.Downloading;
        }

        _error = "";
        try
        {
            Directory.CreateDirectory(_root);
            Directory.CreateDirectory(ModelDir);

            if (!RuntimePresent)
            {
                var runtime = AiModelManifest.RuntimeAssetForCurrentPlatform();
                var archive = Path.Combine(_root, "runtime", runtime.FileName);
                await AiDownloader.DownloadFileAsync(runtime, archive, progress, ct);
                await AiDownloader.ExtractRuntimeAsync(archive, RuntimeDir, runtime.IsTarGz, ct);
                File.Delete(archive);
            }

            await AiDownloader.DownloadFileAsync(
                AiModelManifest.TextModel, TextModelPath, progress, ct);

            if (includeVision)
            {
                await AiDownloader.DownloadFileAsync(
                    AiModelManifest.VisionModel, VisionModelPath, progress, ct);
                await AiDownloader.DownloadFileAsync(
                    AiModelManifest.VisionProjector, VisionProjectorPath, progress, ct);
            }

            WriteSchemas();
            _state = ModelsDownloaded ? AiEngineState.Ready : AiEngineState.NotDownloaded;
            Log.Info($"AI models ready at {_root} (vision {(includeVision ? "included" : "not requested")}).");
        }
        catch (Exception ex)
        {
            _state = AiEngineState.Error;
            _error = ex.Message;
            Log.Error("AI model download failed", ex);
            throw;
        }
    }

    public async Task StartTextAsync(CancellationToken ct)
    {
        if (_disposed) return;
        if (!ModelsDownloaded)
        {
            _state = AiEngineState.NotDownloaded;
            return;
        }
        if (IsReady) return;

        _text?.Dispose();
        _text = null;
        WriteSchemas();
        Directory.CreateDirectory(LogDir);

        var process = new LlamaServerProcess();
        try
        {
            await process.StartAsync(
                RuntimeExe, TextModelPath, null, TextSchemaPath,
                2048, Threads(), Path.Combine(LogDir, "llama-text.log"), ct);
            _text = process;
            _state = AiEngineState.Ready;
            Log.Info($"Built-in AI text server ready at {process.Endpoint} ({AiModelManifest.TextModelName}).");
        }
        catch (Exception ex)
        {
            process.Dispose();
            _state = AiEngineState.Error;
            _error = ex.Message;
            Log.Error("Built-in AI text server failed to start", ex);
            throw;
        }
    }

    public async Task StartVisionAsync(CancellationToken ct)
    {
        if (_disposed) return;
        if (!VisionDownloaded)
        {
            Log.Info("Vision model is not downloaded - image checks stay off until it is.");
            return;
        }
        if (IsVisionReady) return;

        _vision?.Dispose();
        _vision = null;
        WriteSchemas();
        Directory.CreateDirectory(LogDir);

        var process = new LlamaServerProcess();
        try
        {
            await process.StartAsync(
                RuntimeExe, VisionModelPath, VisionProjectorPath, ChoiceSchemaPath,
                2048, Threads(), Path.Combine(LogDir, "llama-vision.log"), ct);
            _vision = process;
            Log.Info($"Built-in AI vision server ready at {process.Endpoint} ({AiModelManifest.VisionModelName}).");
        }
        catch (Exception ex)
        {
            process.Dispose();
            Log.Error("Built-in AI vision server failed to start", ex);
            throw;
        }
    }

    /// <summary>Starts what the current settings ask for. Used on startup and
    /// after a download. A missing vision model is not an error.</summary>
    public async Task StartConfiguredAsync(CancellationToken ct)
    {
        await StartTextAsync(ct);
        if (_settings().AiImageCheckEnabled)
        {
            try { await StartVisionAsync(ct); }
            catch (Exception ex) { Log.Info("AI vision server skipped: " + ex.Message); }
        }
    }

    public void Stop()
    {
        _text?.Dispose();
        _text = null;
        _vision?.Dispose();
        _vision = null;
        if (_state != AiEngineState.Error)
            _state = ModelsDownloaded ? AiEngineState.Ready : AiEngineState.NotDownloaded;
    }

    private void WriteSchemas()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(TextSchemaPath, AiModelManifest.VerdictSchema);
        File.WriteAllText(ChoiceSchemaPath, AiModelManifest.ChoiceSchema);
    }

    private static int Threads() => Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

    private static long Mb(long bytes) => bytes / 1024 / 1024;

    /// <summary>Maps the vision model's forced A/B answer to the annotation:
    /// A = a photo of the item (not a placeholder), B = a graphic/placeholder.</summary>
    public static bool? ChoiceToPlaceholder(string? choice) =>
        (choice ?? "").Trim().ToUpperInvariant() switch
        {
            "A" => false,
            "B" => true,
            _ => null,
        };

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
