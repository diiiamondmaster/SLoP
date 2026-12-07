using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace SLoP.Core.Ai;

/// <summary>One pinned, hash-verified download.</summary>
public sealed record AiAsset(
    string Name,
    string Url,
    string FileName,
    long Bytes,
    string Sha256);

/// <summary>One pinned llama.cpp CPU build for a platform.</summary>
public sealed record AiRuntimeAsset(
    string Name,
    string Url,
    string FileName,
    long Bytes,
    string Sha256,
    bool IsTarGz);

/// <summary>One downloadable text model for the listing reviewer. Every option is
/// pinned (URL + byte size + SHA-256) and evaluated on the SLoP benchmark -
/// see docs/AI_MODEL_EVAL.md for the numbers behind the notes.</summary>
public sealed record AiModelOption(
    string Id,
    string Name,
    string Note,
    string Url,
    string FileName,
    long Bytes,
    string Sha256,
    bool DisableThinking);

/// <summary>One downloadable vision model (model + projector) for the image check.</summary>
public sealed record AiVisionOption(
    string Id,
    string Name,
    string Note,
    AiAsset Model,
    AiAsset Projector);

/// <summary>
/// v7.1: the built-in AI stack, pinned and hash-checked. The app downloads the
/// llama.cpp CPU runtime and the user's chosen GGUF models from their official
/// releases, verifies every byte, and runs the servers on 127.0.0.1. Nothing is
/// bundled in the app zip, so the release stays small and the same code path
/// works on Windows and Linux.
///
/// The text-model list is ordered best-first; the first entry is the default.
/// Model choice was measured on a 227-case benchmark of real eBay titles
/// (docs/AI_MODEL_EVAL.md), not picked by parameter count.
/// </summary>
public static class AiModelManifest
{
    /// <summary>llama.cpp nightly build the runtime hashes are pinned to.</summary>
    public const string LlamaTag = "b13034";

    // ---------------- text models (best first; [0] is the default) ----------------
    // Every entry was benchmarked on the 227-case listing set - the numbers
    // behind the notes are in docs/AI_MODEL_EVAL.md. The default is the best
    // balance of junk-catching, false-kick rate, latency and RAM; the others
    // trade that balance deliberately (speed, size, max accuracy, caution).

    public static readonly IReadOnlyList<AiModelOption> TextModels = new[]
    {
        new AiModelOption(
            "smollm3-3b",
            "SmolLM3 3B",
            "Benchmark winner: 80% accuracy, 90% of junk caught, fewest bad calls under the app's confidence gates. 1.9 GB, ~2.5 GB RAM.",
            "https://huggingface.co/ggml-org/SmolLM3-3B-GGUF/resolve/main/SmolLM3-Q4_K_M.gguf",
            "SmolLM3-Q4_K_M.gguf",
            1_915_305_312,
            "8334b850b7bd46238c16b0c550df2138f0889bf433809008cc17a8b05761863e",
            DisableThinking: true),
        new AiModelOption(
            "qwen25-1.5b",
            "Qwen2.5 1.5B Instruct",
            "The v7.0 default. Nearly as accurate as the winner and about twice as fast. 1.1 GB.",
            "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            1_117_320_736,
            "6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e",
            DisableThinking: false),
        new AiModelOption(
            "qwen35-4b",
            "Qwen3.5 4B",
            "Highest raw accuracy (88%) but the heaviest: needs ~4 GB free RAM; the 4 GB test box OOMed. 2.7 GB.",
            "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/main/Qwen3.5-4B-Q4_K_M.gguf",
            "Qwen3.5-4B-Q4_K_M.gguf",
            2_740_937_888,
            "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4",
            DisableThinking: true),
        new AiModelOption(
            "qwen3-1.7b",
            "Qwen3 1.7B",
            "Newer than Qwen2.5 but slightly behind it here and about twice as slow. 1.1 GB.",
            "https://huggingface.co/unsloth/Qwen3-1.7B-GGUF/resolve/main/Qwen3-1.7B-Q4_K_M.gguf",
            "Qwen3-1.7B-Q4_K_M.gguf",
            1_107_409_472,
            "b139949c5bd74937ad8ed8c8cf3d9ffb1e99c866c823204dc42c0d91fa181897",
            DisableThinking: true),
        new AiModelOption(
            "granite-2b",
            "Granite 3.3 2B Instruct",
            "Very conservative: almost never demotes a real listing, but misses most junk. 1.5 GB.",
            "https://huggingface.co/ibm-granite/granite-3.3-2b-instruct-GGUF/resolve/main/granite-3.3-2b-instruct-Q4_K_M.gguf",
            "granite-3.3-2b-instruct-Q4_K_M.gguf",
            1_545_303_328,
            "ac71e9e32c0bea919b409c5918f69ca74339854b0319c5065e4e9fb6d95c4852",
            DisableThinking: false),
        new AiModelOption(
            "qwen3-0.6b",
            "Qwen3 0.6B",
            "Smallest and fastest, but a weak junk catcher (caught 6% in the benchmark). 0.4 GB.",
            "https://huggingface.co/unsloth/Qwen3-0.6B-GGUF/resolve/main/Qwen3-0.6B-Q4_K_M.gguf",
            "Qwen3-0.6B-Q4_K_M.gguf",
            396_705_472,
            "ac2d97712095a558e31573f62f466a3f9d93990898b0ec79d7c974c1780d524a",
            DisableThinking: true),
    };

    public static AiModelOption DefaultTextModel => TextModels[0];

    /// <summary>The option with this id, or the default when the id is unknown
    /// (settings written by a newer/older build never break the engine).</summary>
    public static AiModelOption TextModelFor(string? id) =>
        TextModels.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? DefaultTextModel;

    // ---------------- vision models (best first; [0] is the default) ----------------

    public static readonly IReadOnlyList<AiVisionOption> VisionModels = new[]
    {
        new AiVisionOption(
            "qwen3vl-2b",
            "Qwen3-VL 2B Instruct",
            "Benchmark winner: 6/7 on the photo-vs-placeholder set, ~2x faster than the 3B, 1.9 GB total.",
            new AiAsset(
                "Vision model - Qwen3-VL 2B Instruct (Q4_K_M)",
                "https://huggingface.co/unsloth/Qwen3-VL-2B-Instruct-GGUF/resolve/main/Qwen3-VL-2B-Instruct-Q4_K_M.gguf",
                "Qwen3-VL-2B-Instruct-Q4_K_M.gguf",
                1_107_410_624,
                "858fcf2a39dc73b26dd86592cb0a5f949b59d1edb365d1dea98e46b02e955e56"),
            new AiAsset(
                "Vision projector - Qwen3-VL 2B mmproj (F16)",
                "https://huggingface.co/unsloth/Qwen3-VL-2B-Instruct-GGUF/resolve/main/mmproj-F16.gguf",
                "mmproj-Qwen3-VL-2B-F16.gguf",
                819_395_232,
                "cd5a851d3928697fa1bd76d459d2cc409b6cf40c9d9682b2f5c8e7c6a9f9630f")),
        new AiVisionOption(
            "qwen25vl-3b",
            "Qwen2.5-VL 3B Instruct",
            "The v7.0 vision model. Solid, but slower and 0.8 GB bigger than the 2B.",
            new AiAsset(
                "Vision model - Qwen2.5-VL 3B Instruct (Q4_K_M)",
                "https://huggingface.co/ggml-org/Qwen2.5-VL-3B-Instruct-GGUF/resolve/main/Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf",
                "Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf",
                1_929_901_056,
                "d02fe9b69ad8cadbbd228e387667af66612c44bed29ffc8eb1e7caf9ac486c12"),
            new AiAsset(
                "Vision projector - Qwen2.5-VL 3B mmproj (Q8_0)",
                "https://huggingface.co/ggml-org/Qwen2.5-VL-3B-Instruct-GGUF/resolve/main/mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf",
                "mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf",
                844_757_728,
                "980c9b2f78c04e6cff93d277ada09e768394f112d75db3b4e9dea8a69f9fb904")),
    };

    public static AiVisionOption DefaultVisionModel => VisionModels[0];

    public static AiVisionOption VisionModelFor(string? id) =>
        VisionModels.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? DefaultVisionModel;

    // ---------------- llama.cpp runtime ----------------

    public static readonly AiRuntimeAsset WindowsX64 = new(
        "llama.cpp CPU runtime (Windows x64)",
        $"https://github.com/ggml-org/llama.cpp/releases/download/{LlamaTag}/llama-{LlamaTag}-bin-win-cpu-x64.zip",
        $"llama-{LlamaTag}-bin-win-cpu-x64.zip",
        25_631_207,
        "63b7306efe1bdafedb0915c3f1f2f0d5c001da19f560b52b3ce2f5662a79af93",
        IsTarGz: false);

    public static readonly AiRuntimeAsset LinuxX64 = new(
        "llama.cpp CPU runtime (Linux x64)",
        $"https://github.com/ggml-org/llama.cpp/releases/download/{LlamaTag}/llama-{LlamaTag}-bin-ubuntu-x64.tar.gz",
        $"llama-{LlamaTag}-bin-ubuntu-x64.tar.gz",
        23_817_832,
        "481b8b0411d9a0e0147b159ebcd3eab20a23cc602d9615f97e748b73266e3c39",
        IsTarGz: true);

    /// <summary>The runtime asset for the current OS/architecture, or null when
    /// the platform has no pinned CPU build (the app is win-x64; Linux x64 is
    /// the future web/headless target).</summary>
    public static AiRuntimeAsset? RuntimeAssetFor(bool isWindows, bool isArm64)
    {
        if (isArm64) return null;
        return isWindows ? WindowsX64 : LinuxX64;
    }

    public static AiRuntimeAsset RuntimeAssetForCurrentPlatform() =>
        RuntimeAssetFor(OperatingSystem.IsWindows(),
            RuntimeInformation.OSArchitecture == Architecture.Arm64)
        ?? throw new PlatformNotSupportedException(
            $"No pinned llama.cpp CPU build for {RuntimeInformation.OSDescription} / " +
            $"{RuntimeInformation.OSArchitecture}. Supported: Windows x64 and Linux x64.");

    // ---------------- forced output schemas ----------------

    /// <summary>Forced output shape for the text model: llama.cpp turns this
    /// schema into a grammar, so even a 0.6B model cannot answer with prose.</summary>
    public const string VerdictSchema = """
        {"type":"object","properties":{"is_the_part":{"type":"boolean"},"confidence":{"type":"number"},"placeholder_image":{"type":"boolean"},"reason":{"type":"string"}},"required":["is_the_part","confidence","placeholder_image","reason"],"additionalProperties":false}
        """;

    /// <summary>Forced output shape for the vision model's A/B thumbnail check.</summary>
    public const string ChoiceSchema = """
        {"type":"object","properties":{"choice":{"type":"string","enum":["A","B"]}},"required":["choice"],"additionalProperties":false}
        """;
}
