using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>
/// The real-world corpus test: 1300+ listings captured from live eBay searches for 16
/// problem models plus every listing stored in a real user's database (v1.1 era, when
/// >90% of results were junk). Each row is hand-labeled:
///   junk  - certainly not a working single card of the target model (accessories,
///           fans, laptop parts, receivers, printers, RAM, wrong models, box-only...)
///   real  - a plausible working card: must NEVER be rejected (may be flagged)
///   flag  - plausible but suspicious: must stay visible (flag), never rejected
///   clean - a normal card: should be neither rejected nor flagged
///
/// This is the "totally perfect filtering" bar: zero junk accepted, zero real cards lost.
/// </summary>
public class RealWorldCorpusTests
{
    private sealed record CorpusRow(string Source, string ModelId, string Title, double Price,
        double Ship, string Condition, string Categories, string Label);

    private static readonly GpuCatalog Catalog = GpuCatalog.LoadDefault();
    private static readonly List<CorpusRow> Rows = LoadRows();

    private static List<CorpusRow> LoadRows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "realworld_corpus.json");
        if (!File.Exists(path))
            throw new InvalidOperationException($"corpus fixture not found next to the test dll: {path}");
        var doc = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(path))!;
        var rows = new List<CorpusRow>();
        foreach (var e in doc)
        {
            rows.Add(new CorpusRow(
                e.GetProperty("source").GetString() ?? "",
                e.GetProperty("modelId").GetString() ?? "",
                e.GetProperty("title").GetString() ?? "",
                e.GetProperty("price").GetDouble(),
                e.GetProperty("ship").GetDouble(),
                e.TryGetProperty("condition", out var c) ? c.GetString() ?? "Used" : "Used",
                e.GetProperty("categories").GetString() ?? "",
                e.GetProperty("label").GetString() ?? "real"));
        }
        return rows;
    }

    private static string? Evaluate(CorpusRow r)
    {
        var model = Catalog.Find(r.ModelId);
        if (model is null) return $"no such model {r.ModelId}";
        var filter = new ListingFilter(Catalog, new FilterOptions());
        var candidate = new ListingCandidate
        {
            ItemId = "test",
            Title = r.Title,
            Price = (decimal)r.Price,
            Shipping = r.Ship > 0 ? (decimal)r.Ship : null,
            Currency = "USD",
            Condition = string.IsNullOrEmpty(r.Condition) ? "Used" : r.Condition,
            Seller = "seller",
            PrimaryCategory = r.Categories,
            CardCount = ListingFilter.DetectCardCount(r.Title),
        };
        return filter.Evaluate(model, candidate);
    }

    public static IEnumerable<object[]> JunkRows() =>
        Rows.Where(r => r.Label == "junk").Select(r => new object[] { r.ModelId, r.Title });

    public static IEnumerable<object[]> RealRows() =>
        Rows.Where(r => r.Label is "real" or "flag" or "clean")
            .Select(r => new object[] { r.ModelId, r.Title, r.Label });

    [Fact]
    public void Corpus_Is_Loaded_And_Sized()
    {
        Assert.True(Rows.Count >= 1300, $"expected >=1300 corpus rows, got {Rows.Count}");
        Assert.True(Rows.Count(r => r.Label == "junk") >= 900);
        Assert.True(Rows.Count(r => r.Label is "real" or "flag" or "clean") >= 380);
        // every model id must exist in the catalog
        foreach (var bad in Rows.Select(r => r.ModelId).Distinct().Where(id => Catalog.Find(id) is null))
            Assert.Fail($"unknown model id in corpus: {bad}");
    }

    [Theory]
    [MemberData(nameof(JunkRows))]
    public void Junk_Is_Rejected(string modelId, string title)
    {
        var row = Rows.First(r => r.ModelId == modelId && r.Title == title && r.Label == "junk");
        var reason = Evaluate(row);
        Assert.True(reason != null, $"'{title}' ({modelId}) is junk but was NOT rejected");
    }

    [Theory]
    [MemberData(nameof(RealRows))]
    public void Real_Cards_Are_Never_Rejected(string modelId, string title, string label)
    {
        var row = Rows.First(r => r.ModelId == modelId && r.Title == title && r.Label == label);
        var reason = Evaluate(row);
        Assert.True(reason == null, $"'{title}' ({modelId}) looks like a real card but was rejected: {reason}");
    }

    [Fact]
    public void Zero_Junk_In_Users_Db_Top_Rank_Would_Be_Stored()
    {
        // The junk that actually polluted the user's price history must all be rejected now.
        var dbJunk = Rows.Where(r => r.Source == "db" && r.Label == "junk").ToList();
        Assert.True(dbJunk.Count >= 170, $"expected >=170 junk rows from the user DB, got {dbJunk.Count}");
        foreach (var r in dbJunk)
        {
            var reason = Evaluate(r);
            Assert.True(reason != null, $"DB junk not rejected: '{r.Title}' ({r.ModelId})");
        }
    }
}
