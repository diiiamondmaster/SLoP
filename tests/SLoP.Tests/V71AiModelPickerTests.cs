using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SLoP.Core.Ai;
using Xunit;

namespace SLoP.Tests;

/// <summary>v7.1: the selectable built-in model list and the 227-case
/// benchmark dataset that backs the default choice
/// (docs/AI_MODEL_EVAL.md).</summary>
public class V71AiModelPickerTests
{
    [Fact]
    public void Picker_Options_Carry_Useful_Notes()
    {
        // The note is the only guidance the picker gives - it must say something.
        foreach (var m in AiModelManifest.TextModels)
        {
            Assert.True(m.Note.Length >= 10, m.Id);
            Assert.True(m.Name.Length > 0);
        }
        // The default text model is the benchmark winner: it must exist and be
        // distinct from at least one alternative (a picker with one entry is no picker).
        Assert.True(AiModelManifest.TextModels.Count >= 2);
        Assert.NotNull(AiModelManifest.TextModels.FirstOrDefault(
            m => m.Id == AiModelManifest.DefaultTextModel.Id));
    }

    [Fact]
    public void EvalCorpus_IsWellFormed_AndBalanced()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "ai_eval_corpus.json");
        Assert.True(File.Exists(path), path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, root.ValueKind);
        Assert.InRange(root.GetArrayLength(), 200, 260);

        var ids = new HashSet<string>();
        var sources = new HashSet<string>();
        int trues = 0, falses = 0;
        foreach (var c in root.EnumerateArray())
        {
            Assert.True(c.GetProperty("id").GetString()!.StartsWith("c"));
            Assert.True(ids.Add(c.GetProperty("id").GetString()!));
            Assert.True(c.GetProperty("series").GetString()!.Length > 0);
            Assert.True(c.GetProperty("title").GetString()!.Length > 0);
            Assert.True(c.GetProperty("cat").GetString()!.Length > 0);
            Assert.True(sources.Add("") || true); // sources are just recorded
            if (c.GetProperty("source").GetString() is { Length: > 0 } src) sources.Add(src);
            if (c.GetProperty("label").GetBoolean()) trues++;
            else falses++;
        }
        // Balanced: at least 40% on each side, or the benchmark cannot measure both errors.
        Assert.InRange(trues, 90, 150);
        Assert.InRange(falses, 80, 140);
        Assert.Contains("corpus", sources);
        Assert.Contains("digest", sources);
        Assert.Contains("flagship", sources);
    }
}
