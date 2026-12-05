using System;
using System.IO;
using System.Linq;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v6.1.1 price display pins. The v5.1 change made every "Best price"
/// column show the bare ITEM price (shipping removed from the displayed number),
/// which read like every price on the page being wrong: the sort key, the charts,
/// $/GB, pts/$100 and the wizard budget all use the item + shipping total, so the
/// column disagreed with everything else. These tests pin the column back to the
/// total, and pin that shipping is never shown twice (no inline ship tag next to
/// a number that already contains it).</summary>
public class V611PriceDisplayTests
{
    private static string? FindRepoFile(params string[] rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 9 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(rel.Prepend(dir.FullName).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string Src(string rel)
    {
        var path = FindRepoFile("src", "GPUScout", rel);
        if (path == null) return "";   // published test layout - assertions below skip
        return File.ReadAllText(path);
    }

    private static string AssertLine(string source, string needle, string file)
    {
        foreach (var line in source.Split('\n'))
            if (line.Contains(needle)) return line.Trim();
        Assert.Fail($"{file} no longer contains \"{needle}\"");
        return "";
    }

    /// <summary>The declaration line plus the few lines of its expression - the
    /// parts list's Best price text is a multi-line switch expression.</summary>
    private static string DeclWindow(string source, string needle, int lines = 5)
    {
        var all = source.Split('\n');
        for (var i = 0; i < all.Length; i++)
        {
            if (!all[i].Contains(needle)) continue;
            return string.Join("\n", all, i, Math.Min(lines, all.Length - i));
        }
        Assert.Fail($"declaration no longer contains \"{needle}\"");
        return "";
    }

    [Fact]
    public void Parts_List_Best_Price_Column_Shows_The_Total()
    {
        var src = Src("Views" + Path.DirectorySeparatorChar + "PartsListPage.axaml.cs");
        if (src.Length == 0) return;
        var window = DeclWindow(src, "public string BestTotalText");
        Assert.Contains("b.Total", window);
        Assert.DoesNotContain("b.Price", window);
        // The stale-price fallback uses the price point's total, not its item price.
        Assert.Contains("Low1Total", window);
        Assert.DoesNotContain("Low1Price", window);
    }

    [Fact]
    public void Cpu_List_Best_Price_Column_Shows_The_Total()
    {
        var src = Src("Views" + Path.DirectorySeparatorChar + "CpuListPage.axaml.cs");
        if (src.Length == 0) return;
        var window = DeclWindow(src, "public string BestTotalText", 3);
        Assert.Contains("b.Total", window);
        Assert.DoesNotContain("b.Price", window);
        Assert.Contains("Low1Total", window);
    }

    [Fact]
    public void Gpu_Deals_Best_Price_Column_Shows_The_Total()
    {
        var src = Src("Views" + Path.DirectorySeparatorChar + "DealsPage.axaml.cs");
        if (src.Length == 0) return;
        var window = DeclWindow(src, "public string LowestText", 3);
        Assert.Contains("b.Total", window);
        Assert.DoesNotContain("b.Price", window);
        Assert.Contains("Low1Total", window);
    }

    [Fact]
    public void Wizard_Part_Peek_Leads_With_The_Total()
    {
        var src = Src("Views" + Path.DirectorySeparatorChar + "WizardPage.axaml.cs");
        if (src.Length == 0) return;
        var line = AssertLine(src, "Text = $\"${l.Total:0}\"", "WizardPage.axaml.cs");
        Assert.Contains("l.Total", line);
        // The shipping share is an "incl." note, never a "+" add-on next to a total.
        Assert.Contains("incl. ${l.Ship:0} ship", src);
        Assert.DoesNotContain("+${l.Ship:0} ship", src);
    }

    [Fact]
    public void Shipping_Is_Never_Shown_Twice_In_A_Column()
    {
        // The v5.0-era inline ship tag ("$9.99 ship") next to a total that already
        // contained shipping is the "shown twice" the owner rejected. It must stay
        // gone from every list page; the per-listing breakdown stays in the drawer.
        foreach (var file in new[] { "PartsListPage.axaml.cs", "CpuListPage.axaml.cs", "DealsPage.axaml.cs" })
        {
            var src = Src("Views" + Path.DirectorySeparatorChar + file);
            if (src.Length == 0) continue;
            Assert.DoesNotContain("ShipInlineText", src);
        }
    }
}
