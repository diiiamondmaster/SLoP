using System;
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

/// <summary>
/// v7.0: the built-in AI stack, pinned and hash-checked. The app downloads the
/// llama.cpp CPU runtime and two small GGUF models from their official releases
/// (GitHub / Hugging Face), verifies every byte, and runs the server on
/// 127.0.0.1. Nothing is bundled in the app zip, so the release stays small and
/// the same code path works on Windows and Linux.
///
/// Model choice, measured on this task (see docs/AI.md):
///  - TEXT  Qwen2.5-1.5B-Instruct Q4_K_M (1.1 GB): 8/8 on the title test below,
///    ~5-7 s per verdict on two CPU cores, strict JSON enforced by llama.cpp's
///    JSON-schema grammar. The 0.5B model scored 4/8 and was rejected.
///  - VISION Qwen2.5-VL-3B-Instruct Q4_K_M + mmproj Q8 (2.7 GB): reads the
///    thumbnail and answers a forced A/B choice ("photo of the item" vs
///    "logo / no-image card / studio render"). The 2B VLM and SmolVLM-500M
///    both misread real photos as placeholders and were rejected.
/// </summary>
public static class AiModelManifest
{
    /// <summary>llama.cpp nightly build the runtime hashes are pinned to.</summary>
    public const string LlamaTag = "b13034";

    public const string TextModelName = "qwen2.5-1.5b-instruct";
    public const string VisionModelName = "qwen2.5-vl-3b-instruct";

    public const string TextModelFile = "qwen2.5-1.5b-instruct-q4_k_m.gguf";
    public const string VisionModelFile = "Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf";
    public const string VisionProjectorFile = "mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf";

    public static readonly AiAsset TextModel = new(
        "Text model - Qwen2.5 1.5B Instruct (Q4_K_M)",
        "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
        TextModelFile,
        1_117_320_736,
        "6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e");

    public static readonly AiAsset VisionModel = new(
        "Vision model - Qwen2.5-VL 3B Instruct (Q4_K_M)",
        "https://huggingface.co/ggml-org/Qwen2.5-VL-3B-Instruct-GGUF/resolve/main/Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf",
        VisionModelFile,
        1_929_901_056,
        "d02fe9b69ad8cadbbd228e387667af66612c44bed29ffc8eb1e7caf9ac486c12");

    public static readonly AiAsset VisionProjector = new(
        "Vision projector - Qwen2.5-VL 3B mmproj (Q8_0)",
        "https://huggingface.co/ggml-org/Qwen2.5-VL-3B-Instruct-GGUF/resolve/main/mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf",
        VisionProjectorFile,
        844_757_728,
        "980c9b2f78c04e6cff93d277ada09e768394f112d75db3b4e9dea8a69f9fb904");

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

    /// <summary>Forced output shape for the text model: llama.cpp turns this
    /// schema into a grammar, so even a 1.5B model cannot answer with prose.</summary>
    public const string VerdictSchema = """
        {"type":"object","properties":{"is_the_part":{"type":"boolean"},"confidence":{"type":"number"},"placeholder_image":{"type":"boolean"},"reason":{"type":"string"}},"required":["is_the_part","confidence","placeholder_image","reason"],"additionalProperties":false}
        """;

    /// <summary>Forced output shape for the vision model's A/B thumbnail check.</summary>
    public const string ChoiceSchema = """
        {"type":"object","properties":{"choice":{"type":"string","enum":["A","B"]}},"required":["choice"],"additionalProperties":false}
        """;

    /// <summary>Downloads needed for text-only review (runtime + text model).</summary>
    public static long TextBytes => WindowsX64.Bytes + TextModel.Bytes;

    /// <summary>Extra bytes when the image check is switched on.</summary>
    public static long VisionBytes => VisionModel.Bytes + VisionProjector.Bytes;
}
