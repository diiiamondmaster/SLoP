using System;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

public class CatalogTests
{
    static CatalogTests()
    {
        Catalog = GpuCatalog.LoadDefault();
    }

    public static readonly GpuCatalog Catalog;

    [Fact]
    public void Loads_98_Models_With_Complete_Data()
    {
        Assert.Equal(98, Catalog.Models.Count);
        Assert.Equal(98, Catalog.Models.Select(m => m.Id).Distinct().Count());
        foreach (var m in Catalog.Models)
        {
            Assert.True(m.TimeSpyGraphics > 0, $"{m.Id} missing Time Spy score");
            Assert.True(m.VramGb > 0, $"{m.Id} missing VRAM");
            Assert.True(m.TdpW > 0, $"{m.Id} missing TDP");
            Assert.True(m.MsrpUsd > 0, $"{m.Id} missing MSRP");
            Assert.True(m.VramSpeedGbps > 0, $"{m.Id} missing VRAM speed");
            Assert.True(m.BandwidthGBs > 0, $"{m.Id} missing bandwidth");
            Assert.False(string.IsNullOrEmpty(m.SearchQuery));
            Assert.True(m.IncludePatterns.Length + m.LooseIncludePatterns.Length > 0,
                $"{m.Id} has neither strict nor loose include patterns");
            Assert.True(m.MentionPatterns.Length > 0, $"{m.Id} has no mention patterns");
        }
        Assert.Equal(55, Catalog.Models.Count(m => m.Brand == "NVIDIA"));
        Assert.Equal(7, Catalog.Models.Count(m => m.Brand == "Intel"));
        Assert.Equal(36, Catalog.Models.Count(m => m.Brand == "AMD"));
    }

    [Fact]
    public void Time_Spy_Hierarchy_Is_Sane()
    {
        double Ts(string id) => Catalog.Find(id)!.TimeSpyGraphics;
        Assert.True(Ts("gtx-1060-6gb") < Ts("gtx-1070") && Ts("gtx-1070") < Ts("gtx-1080") && Ts("gtx-1080") < Ts("gtx-1080-ti"));
        Assert.True(Ts("rtx-2060") < Ts("rtx-2070") && Ts("rtx-2070") < Ts("rtx-2080") && Ts("rtx-2080") < Ts("rtx-2080-ti"));
        // Titan RTX is the same chip class as the 2080 Ti: with real-world user averages
        // (v1.3 data basis) the 2080 Ti average sits slightly ABOVE the Titan RTX because
        // 2080 Ti owners overclock heavily - they must be within ~6% of each other.
        Assert.True(Math.Abs(Ts("titan-rtx") - Ts("rtx-2080-ti")) / Ts("rtx-2080-ti") < 0.06, "Titan RTX vs 2080 Ti out of family");
        Assert.True(Ts("rtx-3060-12gb") < Ts("rtx-3070") && Ts("rtx-3070") < Ts("rtx-3080-10gb") && Ts("rtx-3080-10gb") < Ts("rtx-3090"));
        Assert.True(Ts("rtx-4060") < Ts("rtx-4070") && Ts("rtx-4070") < Ts("rtx-4070-ti") && Ts("rtx-4070-ti") < Ts("rtx-4080") && Ts("rtx-4080") < Ts("rtx-4090"));
        Assert.True(Ts("rx-580-8gb") < Ts("rx-590"));
        Assert.True(Ts("rx-6600") < Ts("rx-6700-xt") && Ts("rx-6700-xt") < Ts("rx-6800-xt") && Ts("rx-6800-xt") < Ts("rx-6900-xt"));
        Assert.True(Ts("rx-7700-xt") < Ts("rx-7800-xt") && Ts("rx-7800-xt") < Ts("rx-7900-xt") && Ts("rx-7900-xt") < Ts("rx-7900-xtx"));
        Assert.True(Ts("rtx-3080-10gb") < Ts("rtx-3080-12gb") && Ts("rtx-3080-12gb") < Ts("rtx-3080-ti"));
    }

    [Theory]
    [InlineData("rtx-3080-10gb", "MSI GeForce RTX 3080 Ventus 3X 10G OC", true)]
    [InlineData("rtx-3080-10gb", "NVIDIA GeForce RTX 3080 Ti Founders Edition", false)]
    [InlineData("rtx-3080-10gb", "EVGA RTX 3080 12GB FTW3 Ultra Gaming", false)]
    [InlineData("rtx-3080-12gb", "EVGA RTX 3080 12GB FTW3 Ultra Gaming", true)]
    [InlineData("rtx-3080-12gb", "GTX 1080 Ti 12GB custom", false)]
    [InlineData("rtx-3080-ti", "NVIDIA GeForce RTX 3080 Ti Founders Edition", true)]
    [InlineData("gtx-1060-3gb", "Gigabyte GTX 1060 Windforce OC 3GB", true)]
    [InlineData("gtx-1060-3gb", "Gigabyte GTX 1060 WINDFORCE 6GB", false)]
    [InlineData("gtx-1060-6gb", "ASUS GTX 1060 6GB Dual OC", true)]
    [InlineData("rx-580-8gb", "Sapphire Pulse Radeon RX 580 8GB", true)]
    [InlineData("rx-580-8gb", "XFX RX 580 4GB GTS Black", false)]
    [InlineData("rx-580-8gb", "AMD Radeon RX 580 2048SP 8GB", false)]
    [InlineData("rx-580-4gb", "XFX RX 580 4GB GTS Black", true)]
    [InlineData("rx-570-4gb", "MSI Radeon RX 570 Armor 8GB OC", false)]
    [InlineData("rx-570-8gb", "MSI Radeon RX 570 Armor 8GB OC", true)]
    [InlineData("rx-7900-xt", "AMD Radeon RX 7900 XT Reference", true)]
    [InlineData("rx-7900-xt", "AMD Radeon RX 7900 XTX Reference", false)]
    [InlineData("rx-7900-xtx", "AMD Radeon RX 7900 XTX Reference", true)]
    [InlineData("rtx-4070-ti", "Gigabyte RTX 4070 Ti Gaming OC", true)]
    [InlineData("rtx-4070-ti", "Gigabyte RTX 4070 Ti Super Gaming OC", false)]
    [InlineData("rtx-4070-ti-super", "Gigabyte RTX 4070 Ti Super Gaming OC", true)]
    [InlineData("rtx-4070", "Zotac RTX 4070 Twin Edge", true)]
    [InlineData("rtx-4070", "Zotac RTX 4070 Super Twin Edge", false)]
    [InlineData("rtx-4060", "RTX 4060 Dual OC 8GB", true)]
    [InlineData("rtx-4060", "RTX 4060 Ti 16GB", false)]
    [InlineData("rx-6600", "ASRock RX 6600 Challenger D 8GB", true)]
    [InlineData("rx-6600", "ASRock RX 6600 XT Challenger D 8GB", false)]
    [InlineData("rx-5700", "Sapphire Pulse RX 5700 8GB", true)]
    [InlineData("rx-5700", "Sapphire Pulse RX 5700 XT 8GB", false)]
    [InlineData("titan-x-maxwell", "NVIDIA TITAN X Pascal 12GB", false)]
    [InlineData("titan-x-maxwell", "NVIDIA Titan Xp 12GB", false)]
    [InlineData("titan-x-maxwell", "NVIDIA GeForce GTX TITAN X 12GB GDDR5 Graphics Card", true)]
    [InlineData("titan-x-maxwell", "Nvidia Titan X Graphics Card", true)]
    [InlineData("titan-xp", "NVIDIA TITAN X Pascal 12GB", true)]
    [InlineData("titan-xp", "NVIDIA Titan Xp 12GB", true)]
    [InlineData("titan-xp", "NVIDIA Titan X (Pascal) 12GB GDDR5X", true)]
    [InlineData("titan-xp", "NVIDIA GeForce GTX Titan X (Maxwell) 12GB", false)]
    [InlineData("gtx-1050", "EVGA GTX 1050 Ti SC Gaming 4GB", false)]
    [InlineData("gtx-1050-ti", "EVGA GTX 1050 Ti SC Gaming 4GB", true)]
    [InlineData("gtx-1660", "GTX 1660 Super Gaming X", false)]
    [InlineData("gtx-1660-super", "GTX 1660 Super Gaming X", true)]
    [InlineData("rtx-3050-8gb", "RTX 3050 8GB Dual OC", true)]
    [InlineData("rtx-3050-8gb", "RTX 3050 6GB Low Profile", false)]
    [InlineData("rtx-3050-6gb", "RTX 3050 6GB Low Profile", true)]
    [InlineData("rx-5500-xt-8gb", "Sapphire Pulse RX 5500 XT 8GB", true)]
    [InlineData("rx-5500-xt-4gb", "Sapphire Pulse RX 5500 XT 4GB", true)]
    [InlineData("rx-5500-xt-8gb", "Sapphire Pulse RX 5500 XT 4GB", false)]
    [InlineData("rtx-3060-12gb", "RTX 3060 12GB Gaming OC", true)]
    [InlineData("rtx-3060-8gb", "RTX 3060 8GB Gaming OC", true)]
    [InlineData("rtx-3060-ti", "RTX 3060 Ti 8GB Gaming OC", true)]
    [InlineData("rtx-3060-12gb", "RTX 3060 Ti 8GB Gaming OC", false)]
    [InlineData("rtx-2080", "RTX 2080 Super X Trio", false)]
    [InlineData("rtx-2080-super", "RTX 2080 Super X Trio", true)]
    [InlineData("rx-6800", "AMD Radeon RX 6800 16GB", true)]
    [InlineData("rx-6800", "AMD Radeon RX 6800 XT 16GB", false)]
    [InlineData("rx-6800-xt", "AMD Radeon RX 6800 XT 16GB", true)]
    [InlineData("rx-590", "RX 590 Fatboy 8GB", true)]
    [InlineData("rx-590", "GTX 1060 6GB", false)]
    [InlineData("rx-vega-56", "Sapphire RX Vega 56 8GB", true)]
    [InlineData("rx-vega-64", "Sapphire RX Vega 64 8GB", true)]
    [InlineData("radeon-vii", "AMD Radeon VII 16GB HBM2", true)]
    [InlineData("rx-7900-gre", "AMD Radeon RX 7900 GRE 16GB", true)]
    [InlineData("rx-7900-gre", "AMD Radeon RX 7900 XT", false)]
    [InlineData("rtx-4080", "RTX 4080 Super Eagle OC", false)]
    [InlineData("rtx-4080-super", "RTX 4080 Super Eagle OC", true)]
    [InlineData("rtx-3070", "RTX 3070 Ti Ventus", false)]
    [InlineData("rtx-3070-ti", "RTX 3070 Ti Ventus", true)]
    [InlineData("gt-1030", "ASUS GT 1030 2GB GDDR5", true)]
    [InlineData("gt-1030", "ASUS GT 1030 DDR4 2GB", false)]
    public void TitleMatching_Separates_Siblings(string modelId, string title, bool expected)
    {
        var m = Catalog.Find(modelId);
        Assert.NotNull(m);
        Assert.Equal(expected, Catalog.TitleMatches(m!, title));
    }
}
