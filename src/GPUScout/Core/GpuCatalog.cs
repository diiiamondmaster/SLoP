using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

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
            m.ExcludeRegex = Compile(m.ExcludePatterns);
            m.RequireRegex = Compile(m.RequirePatterns);
        }
    }

    private static Regex[] Compile(string[] patterns) =>
        patterns.Select(p => new Regex(p, RxOpts)).ToArray();

    public static GpuCatalog LoadDefault()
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

    /// <summary>Does the listing title refer to this model? (include ANY + require ANY + exclude NONE)
    /// Exclude patterns are forgiven when the excluded token is directly negated
    /// ("not a 3080 Ti" is a plain 3080 listing, not a Ti).</summary>
    public bool TitleMatches(GpuModel model, string title)
    {
        if (model.RequireRegex is { Length: > 0 } &&
            !model.RequireRegex.Any(r => r.IsMatch(title))) return false;
        if (model.IncludeRegex is null || model.IncludeRegex.Length == 0) return false;
        if (!model.IncludeRegex.Any(r => r.IsMatch(title))) return false;
        if (model.ExcludeRegex != null)
            foreach (var r in model.ExcludeRegex)
            {
                var m = r.Match(title);
                if (m.Success && !NegationBeforeRx.IsMatch(title[Math.Max(0, m.Index - 24)..m.Index]))
                    return false;
            }
        return true;
    }

    private sealed class CatalogDoc
    {
        public int SchemaVersion { get; set; }
        public List<GpuModel> Models { get; set; } = new();
    }
}
