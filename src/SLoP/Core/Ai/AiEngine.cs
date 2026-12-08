using System;
using System.Diagnostics;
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
/// v7.1: the built-in local-AI engine. It owns the llama.cpp runtime, the
/// user-selected pinned GGUF models and the two localhost llama-server processes
/// (text and vision). Everything is UI-agnostic - a future Linux/web build can
/// construct this class with the same settings and call the same HTTP endpoints.
///
/// Lifecycle: download once (Settings button or automatically on first enable),
/// then start the text server when AI review is enabled; the vision server is
/// only started when the image check is on. Both are killed on shutdown. Changing
/// the model selection restarts the affected server with the new file.
/// </summary>
public sealed class AiEngine : IDisposable
{
    private readonly Func<AppSettings> _settings;
    private readonly string _root;
    private readonly object _gate = new();
    private LlamaServerProcess? _text;
    private LlamaServerProcess? _vision;
    private string _runningTextModelId = "";
    private string _runningVisionModelId = "";
    private AiEngineState _state = AiEngineState.NotDownloaded;
    private string _error = "";
    private bool _disposed;
    /// <summary>v7.4.1: serializes server startup. Startup, a Settings save and
    /// the background reviewer can all call StartConfiguredAsync at the same
    /// time; without this gate each caller passed the IsReady check and started
    /// its own llama-server, leaving orphaned processes eating RAM.</summary>
    private readonly SemaphoreSlim _startGate = new(1, 1);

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

    public AiModelOption SelectedTextModel =>
        AiModelManifest.TextModelFor(_settings().AiTextModelId);
    public AiVisionOption SelectedVisionModel =>
        AiModelManifest.VisionModelFor(_settings().AiVisionModelId);

    public string TextModelPath => Path.Combine(ModelDir, SelectedTextModel.FileName);
    public string VisionModelPath => Path.Combine(ModelDir, SelectedVisionModel.Model.FileName);
    public string VisionProjectorPath => Path.Combine(ModelDir, SelectedVisionModel.Projector.FileName);
    public string TextModelName => SelectedTextModel.Name;
    public string VisionModelName => SelectedVisionModel.Name;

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
        new FileInfo(TextModelPath).Length == SelectedTextModel.Bytes;

    public bool VisionDownloaded =>
        File.Exists(VisionModelPath) &&
        new FileInfo(VisionModelPath).Length == SelectedVisionModel.Model.Bytes &&
        File.Exists(VisionProjectorPath) &&
        new FileInfo(VisionProjectorPath).Length == SelectedVisionModel.Projector.Bytes;

    public bool IsReady => _text is { IsRunning: true } && _runningTextModelId == SelectedTextModel.Id;
    public bool IsVisionReady => _vision is { IsRunning: true } && _runningVisionModelId == SelectedVisionModel.Id;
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
                return $"Models not downloaded. Text {SelectedTextModel.Name} " +
                       $"{Mb(SelectedTextModel.Bytes)} MB; vision {SelectedVisionModel.Name} " +
                       $"{Mb(SelectedVisionModel.Model.Bytes + SelectedVisionModel.Projector.Bytes)} MB (optional).";
            if (!IsReady) return "Models downloaded - the local server starts on the next scan.";
            if (s.AiImageCheckEnabled && !IsVisionReady)
                return "Text model running; the vision model is still starting (or failed).";
            return s.AiImageCheckEnabled && IsVisionReady
                ? $"Running: {SelectedTextModel.Name} + {SelectedVisionModel.Name}."
                : $"Running: {SelectedTextModel.Name} (image check off).";
        }
    }

    /// <summary>Downloads the runtime and the selected text model, plus the
    /// selected vision pair when the image check is enabled. Existing complete
    /// files are skipped, so switching models only downloads the new file.</summary>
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

            var text = SelectedTextModel;
            await AiDownloader.DownloadFileAsync(
                new AiAsset(text.Name, text.Url, text.FileName, text.Bytes, text.Sha256),
                TextModelPath, progress, ct);

            if (includeVision)
            {
                var vision = SelectedVisionModel;
                await AiDownloader.DownloadFileAsync(vision.Model, VisionModelPath, progress, ct);
                await AiDownloader.DownloadFileAsync(vision.Projector, VisionProjectorPath, progress, ct);
            }

            WriteSchemas();
            _state = ModelsDownloaded ? AiEngineState.Ready : AiEngineState.NotDownloaded;
            Log.Info($"AI models ready at {_root} " +
                     $"(text {text.Name}, vision {(includeVision ? SelectedVisionModel.Name : "not requested")}).");
        }
        catch (Exception ex)
        {
            _state = AiEngineState.Error;
            _error = ex.Message;
            Log.Error("AI model download failed", ex);
            throw;
        }
    }

    /// <summary>v7.4.1: kill llama-server processes left behind by an earlier
    /// build (the startup race could orphan several). Only processes whose
    /// executable lives under this app's runtime folder are touched - never a
    /// server another program or another install started.</summary>
    public void KillOrphanedServers()
    {
        try
        {
            var dir = RuntimeDir;
            foreach (var p in Process.GetProcessesByName("llama-server"))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) &&
                        path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                        p.Kill(entireProcessTree: true);
                }
                catch { /* inaccessible process - not ours */ }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { /* diagnostics only */ }
    }

    public async Task StartTextAsync(CancellationToken ct)
    {
        await _startGate.WaitAsync(ct);
        try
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
        _runningTextModelId = "";
        WriteSchemas();
        Directory.CreateDirectory(LogDir);

        var model = SelectedTextModel;
        var process = new LlamaServerProcess();
        try
        {
            await process.StartAsync(
                RuntimeExe, TextModelPath, null, TextSchemaPath,
                2048, Threads(), Path.Combine(LogDir, "llama-text.log"), ct,
                model.DisableThinking);
            _text = process;
            _runningTextModelId = model.Id;
            _state = AiEngineState.Ready;
            Log.Info($"Built-in AI text server ready at {process.Endpoint} ({model.Name}).");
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
        finally { _startGate.Release(); }
    }

    public async Task StartVisionAsync(CancellationToken ct)
    {
        await _startGate.WaitAsync(ct);
        try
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
        _runningVisionModelId = "";
        WriteSchemas();
        Directory.CreateDirectory(LogDir);

        var model = SelectedVisionModel;
        var process = new LlamaServerProcess();
        try
        {
            await process.StartAsync(
                RuntimeExe, VisionModelPath, VisionProjectorPath, ChoiceSchemaPath,
                2048, Threads(), Path.Combine(LogDir, "llama-vision.log"), ct);
            _vision = process;
            _runningVisionModelId = model.Id;
            Log.Info($"Built-in AI vision server ready at {process.Endpoint} ({model.Name}).");
        }
        catch (Exception ex)
        {
            process.Dispose();
            Log.Error("Built-in AI vision server failed to start", ex);
            throw;
        }
        }
        finally { _startGate.Release(); }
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
        _runningTextModelId = "";
        _vision?.Dispose();
        _vision = null;
        _runningVisionModelId = "";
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
