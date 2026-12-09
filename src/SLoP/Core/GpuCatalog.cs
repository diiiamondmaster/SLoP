using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SLoP.Core;

/// <summary>Loads the baked-in GPU catalog (embedded JSON) and matches listing titles to models.</summary>
public sealed class GpuCatalog
{
    public IReadOnlyList<GpuModel> Models { get; }
    private static readonly RegexOptions RxOpts = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    public GpuCatalog(IReadOnlyList<GpuModel> models)
    {
        Models = models;
        foreach (var m in models)
        {
            m.IncludeRegex = Compile(m.IncludePatterns);
            m.LooseIncludeRegex = Compile(m.LooseIncludePatterns);
            m.ContextRegex = Compile(m.ContextPatterns);
            m.MentionRegex = Compile(m.MentionPatterns is { Length: > 0 } ? m.MentionPatterns : m.IncludePatterns);
            m.ExcludeRegex = Compile(m.ExcludePatterns);
            m.RequireRegex = Compile(m.RequirePatterns);
        }
    }

    private static Regex[] Compile(string[] patterns) =>
        patterns.Select(p => new Regex(p, RxOpts)).ToArray();

    private static GpuCatalog? _default;

    /// <summary>The catalog is immutable and deserializing the embedded JSON is
    /// non-trivial, so the default catalog is built once per process. Callers that
    /// need a separate instance (tests that mutate models) use the constructor.</summary>
    public static GpuCatalog LoadDefault() => _default ??= LoadDefaultCore();

    private static GpuCatalog LoadDefaultCore()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("gpu_catalog.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("gpu_catalog.json embedded resource not found");
        using var stream = asm.GetManifestResourceStream(resName)!;
        using var reader = new StreamReader(stream);
        var doc = JsonSerializer.Deserialize<CatalogDoc>(reader.ReadToEnd(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("gpu_catalog.json could not be parsed");
        return new GpuCatalog(doc.Models);
    }

    public GpuModel? Find(string id) => Models.FirstOrDefault(m => m.Id == id);

    private static readonly Regex NegationBeforeRx =
        new(@"\b(?:not|no|non|never|without)\s+(?:a\s+|an\s+|the\s+)?(?:\S+\s+){0,2}$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>VRAM-shaped exclude matches ("4gb", "8g", "12gb") - never negated.</summary>
    private static readonly Regex VramShapeRx =
        new(@"^\d{1,2}\s*g[bb]?e?d?\d*$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Does the listing title refer to this model?
    ///  1. a STRICT include token ("gtx 1060", "radeon ... 570") is self-sufficient;
    ///  2. a LOOSE token (bare "1060", AMD's "rx 570", "titan xp") additionally needs a
    ///     GPU-context word so Yamaha RX-570 receivers, Kingston PC2-6400 RAM, LEGO Titan XP
    ///     sets and 2003's GeForce FX 5600 XT can never match;
    ///  3. exclude patterns reject siblings/other variants - forgiven when the excluded
    ///     token is directly negated ("not a 3080 Ti"), EXCEPT VRAM conflicts which are
    ///     never forgiven ("(not XT) 4GB" is still a 4GB card).
    /// </summary>
    public bool TitleMatches(GpuModel model, string title)
    {
        if (model.RequireRegex is { Length: > 0 } &&
            !model.RequireRegex.Any(r => r.IsMatch(title))) return false;

        var strict = model.IncludeRegex is { Length: > 0 } && model.IncludeRegex.Any(r => r.IsMatch(title));
        var loose = !strict && model.LooseIncludeRegex is { Length: > 0 } && model.LooseIncludeRegex.Any(r => r.IsMatch(title));
        if (!strict && !loose) return false;
        if (loose && (model.ContextRegex is not { Length: > 0 } || !model.ContextRegex.Any(r => r.IsMatch(title))))
            return false;

        if (model.ExcludeRegex != null)
            foreach (var r in model.ExcludeRegex)
            {
                var m = r.Match(title);
                if (!m.Success) continue;
                if (VramShapeRx.IsMatch(m.Value)) return false;      // VRAM conflicts are never forgiven
                if (!NegationBeforeRx.IsMatch(title[Math.Max(0, m.Index - 24)..m.Index]))
                    return false;
            }
        return true;
    }

    /// <summary>All patterns used for cross-model mention detection in ListingFilter.</summary>
    public static Regex[] MentionMatchers(GpuModel model)
    {
        var mention = model.MentionRegex ?? Array.Empty<Regex>();
        var strict = model.IncludeRegex ?? Array.Empty<Regex>();
        var loose = model.LooseIncludeRegex ?? Array.Empty<Regex>();
        return mention.Concat(strict).Concat(loose).ToArray();
    }

    private sealed class CatalogDoc
    {
        public int SchemaVersion { get; set; }
        public List<GpuModel> Models { get; set; } = new();
    }
}
