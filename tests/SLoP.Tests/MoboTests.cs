using System;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

public class MoboTests
{
    private readonly PartListingFilter _filter = new(new PartFilterOptions());

    private static PartSeries S(string id) =>
        PartsCatalog.Find(id) ?? throw new ArgumentException($"no series {id}");

    private static ListingCandidate L(string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string conditionId = "3000",
        string category = "Motherboards | Computers/Tablets & Networking") => new()
    {
        ItemId = "m1", Title = title, Price = price, Shipping = ship, Currency = "USD",
        Condition = condition, ConditionId = conditionId, PrimaryCategory = category, Seller = "s",
        SellerFeedbackScore = 500, SellerFeedbackPct = 99.2,
    };

    private PartListing? Eval(string seriesId, string title, decimal price, decimal? ship = 0m,
        string category = "Motherboards | Computers/Tablets & Networking") =>
        _filter.Evaluate(S(seriesId), L(title, price, ship, category: category), null);

    [Fact]
    public void One_Series_Per_Socket()
    {
        // v4.0: LGA 1151 split into v1/v2 - 13 series now.
        Assert.Equal(13, PartsCatalog.MotherboardSeries.Count());
        Assert.NotNull(PartsCatalog.Find("mobo-lga-1700"));
        Assert.NotNull(PartsCatalog.Find("mobo-lga-2011-3"));
        Assert.NotNull(PartsCatalog.Find("mobo-am4"));
        Assert.NotNull(PartsCatalog.Find("mobo-str4"));
        Assert.NotNull(PartsCatalog.Find("mobo-lga-1151-v1"));
        Assert.NotNull(PartsCatalog.Find("mobo-lga-1151-v2"));
        // Snapshots carry a form_factor column for the future spec database.
        var row = new ListingSnapshotRow { ItemId = "x", FormFactor = "ATX" };
        Assert.Equal("ATX", row.FormFactor);
    }

    [Fact]
    public void Working_Consumer_Board_Is_Clean()
    {
        var p = Eval("mobo-lga-1700",
            "ASUS Prime Z690-P LGA 1700 ATX Motherboard with I/O shield - tested working", 118.00m, 12.99m);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);

        var q = Eval("mobo-am4", "MSI B550 Tomahawk AM4 ATX gaming motherboard, tested, IO shield included", 89.00m);
        Assert.NotNull(q);
        Assert.Equal("", q!.FlagReason);
    }

    [Theory]
    [InlineData("mobo-lga-1700", "ASUS Prime Z790-P WiFi LGA 1700 ATX motherboard tested")]
    [InlineData("mobo-lga-1200", "MSI MAG B560M Mortar LGA 1200 mATX motherboard working")]
    [InlineData("mobo-lga-1155", "ASRock Z77 Extreme4 LGA 1155 ATX motherboard")]
    [InlineData("mobo-lga-1150", "Gigabyte GA-Z97X-UD3H LGA 1150 ATX motherboard tested")]
    [InlineData("mobo-lga-1151-v1", "ASUS Prime H110M-A DDR4 LGA 1151 ATX motherboard tested")]
    [InlineData("mobo-lga-1151-v1", "MSI B250M PRO-VDH LGA 1151 motherboard working")]
    [InlineData("mobo-lga-1151-v1", "ASUS ROG STRIX Z270-E Gaming LGA 1151 motherboard")]
    [InlineData("mobo-lga-1151-v1", "Supermicro X11SSM+-F C236 LGA 1151 Xeon E3 motherboard")]
    [InlineData("mobo-lga-1151-v2", "MSI B360M PRO-VDH LGA 1151 motherboard tested working")]
    [InlineData("mobo-lga-1151-v2", "Gigabyte Z390 Aorus Elite LGA 1151 motherboard")]
    [InlineData("mobo-lga-1151-v2", "ASUS Prime H310M-E R2.0 LGA 1151 motherboard working")]
    [InlineData("mobo-lga-1151-v2", "ASRock B365M-HDV LGA 1151 motherboard tested")]
    [InlineData("mobo-lga-1700", "MSI PRO B760M-A LGA 1700 motherboard tested working")]
    [InlineData("mobo-lga-1851", "ASUS ROG Strix Z890-E LGA 1851 motherboard")]
    [InlineData("mobo-lga-2011", "ASUS P9X79 LE LGA 2011 X79 motherboard working")]
    [InlineData("mobo-lga-2011-3", "ASUS X99-A II LGA 2011-3 motherboard tested")]
    [InlineData("mobo-lga-3647", "Supermicro X11SPL-F LGA 3647 C621 motherboard")]
    [InlineData("mobo-am5", "Gigabyte B650 Aorus Elite AX AM5 motherboard tested")]
    [InlineData("mobo-str4", "ASUS ROG Zenith Extreme X399 Threadripper motherboard")]
    public void Socket_Confirmed_By_Chipset_Or_Socket_Token(string seriesId, string title)
    {
        var p = Eval(seriesId, title, 99.00m);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
    }

    [Theory]
    [InlineData("mobo-lga-1700", "MSI MAG B550 Tomahawk AM4 ATX motherboard")]   // AM4 board in the 1700 series
    [InlineData("mobo-lga-1700", "ASUS Prime Z690-P DDR4 motherboard for parts")]  // for parts
    [InlineData("mobo-lga-1700", "ASUS Prime Z690-P bent socket pins, untested")] // dead
    [InlineData("mobo-lga-1700", "ASUS Prime Z690-P, no I/O shield")]             // shield missing
    [InlineData("mobo-lga-1700", "ASUS Prime Z690-P - IO shield not included")]   // shield missing (specifics)
    [InlineData("mobo-lga-1700", "ASUS Prime Z690-P mini-ITX motherboard")]       // ITX not tracked yet
    [InlineData("mobo-lga-1700", "ASUS Prime Z690-P E-ATX motherboard")]          // EATX not tracked yet
    [InlineData("mobo-lga-1700", "Dell OptiPlex 7010 motherboard 0TDG4V")]        // OEM
    [InlineData("mobo-lga-1700", "HP ProDesk 400 G7 motherboard")]                // OEM
    [InlineData("mobo-lga-1700", "Lenovo ThinkCentre M70c LGA 1200 board")]       // OEM
    [InlineData("mobo-lga-1700", "HP laptop motherboard DA0N32MB8F0 No CPU/RAM")]// laptop
    [InlineData("mobo-lga-1700", "ASUS Z690 motherboard with CPU bundle")]       // combo
    [InlineData("mobo-lga-1700", "i9 12900K + Z690 motherboard combo")]           // combo
    [InlineData("mobo-lga-1700", "MSI Z690 IO shield only")]                      // accessory
    [InlineData("mobo-lga-1700", "MSI Z690 replacement IO shield")]               // accessory
    [InlineData("mobo-lga-1700", "MSI Z690 manual + cables kit")]                  // accessory
    [InlineData("mobo-lga-1700", "ASUS Z690 untested pull")]                       // untested
    public void Junk_And_Wrong_Socket_Are_Rejected(string seriesId, string title)
    {
        // v7.9: a junk board can be a NAMED reject ("board + CPU/RAM bundle") - it
        // still never enters the list; a clean listing would still fail.
        var part = Eval(seriesId, title, 79.00m);
        Assert.True(part == null || !string.IsNullOrEmpty(part.RejectReason));
    }

    [Fact]
    public void Socket_Tokens_Are_Unambiguous()
    {
        // A Z690 board never matches the 1200 series; an X99 never matches X79.
        Assert.Null(Eval("mobo-lga-1200", "ASUS Prime Z690-P LGA 1700 motherboard", 110m));
        Assert.Null(Eval("mobo-lga-2011", "ASUS X99-A II LGA 2011-3 motherboard", 90m));
        Assert.Null(Eval("mobo-lga-2011-3", "ASUS P9X79 LE X79 LGA 2011 motherboard", 90m));
        // "2011" alone is X79; "2011-3" or v3/v4 wording is X99.
        Assert.NotNull(Eval("mobo-lga-2011", "ASUS P9X79 LGA 2011 motherboard", 90m));
        Assert.NotNull(Eval("mobo-lga-2011-3", "ASUS X99-A motherboard", 90m));
        // TRX40/X570 (sTRX4) never matches the X399 series.
        Assert.Null(Eval("mobo-str4", "ASUS ROG Strix TRX40-XE Gaming motherboard", 300m));
    }

    /// <summary>v4.0 - the LGA 1151 generation split (owner spec, the build
    /// wizard's critical compatibility rule). A v1 (100/200-series) board is
    /// NEVER a v2 (300-series) board and vice versa; a title naming no chipset
    /// names no generation and is rejected on both series rather than guessed
    /// onto one; and the two series share ONE socket-name query, so the routing
    /// is purely local chipset evidence.</summary>
    [Fact]
    public void Lga1151_Generations_Route_Separately()
    {
        // v1 chipsets route to the v1 series and are REJECTED by v2.
        Assert.NotNull(Eval("mobo-lga-1151-v1", "Gigabyte GA-H110M-A DDR4 LGA 1151 motherboard tested", 45m));
        Assert.Null(Eval("mobo-lga-1151-v2", "Gigabyte GA-H110M-A DDR4 LGA 1151 motherboard tested", 45m));
        Assert.NotNull(Eval("mobo-lga-1151-v1", "ASUS Prime B250M-A LGA 1151 motherboard working", 55m));
        Assert.Null(Eval("mobo-lga-1151-v2", "ASUS Prime B250M-A LGA 1151 motherboard working", 55m));
        Assert.NotNull(Eval("mobo-lga-1151-v1", "MSI Z270 GAMING M7 LGA 1151 motherboard", 95m));
        Assert.Null(Eval("mobo-lga-1151-v2", "MSI Z270 GAMING M7 LGA 1151 motherboard", 95m));
        // Xeon E3 v5/v6 chipsets (C232/C236) are v1.
        Assert.NotNull(Eval("mobo-lga-1151-v1", "Supermicro X11SSM+-F C236 LGA 1151 Xeon E3 motherboard", 120m));
        Assert.Null(Eval("mobo-lga-1151-v2", "Supermicro X11SSM+-F C236 LGA 1151 Xeon E3 motherboard", 120m));

        // v2 chipsets route to the v2 series and are REJECTED by v1.
        Assert.NotNull(Eval("mobo-lga-1151-v2", "MSI MAG Z390 TOMAHAWK LGA 1151 motherboard tested", 115m));
        Assert.Null(Eval("mobo-lga-1151-v1", "MSI MAG Z390 TOMAHAWK LGA 1151 motherboard tested", 115m));
        Assert.NotNull(Eval("mobo-lga-1151-v2", "Gigabyte H310M S2P LGA 1151 motherboard working", 48m));
        Assert.Null(Eval("mobo-lga-1151-v1", "Gigabyte H310M S2P LGA 1151 motherboard working", 48m));
        // Coffee Lake Xeon E chipsets (C242/C246) are v2 - C246 was previously
        // (wrongly) listed under LGA 3647.
        Assert.NotNull(Eval("mobo-lga-1151-v2", "Supermicro X11SCL-F C242 LGA 1151 Xeon E motherboard", 140m));
        Assert.Null(Eval("mobo-lga-3647", "Supermicro X11SCL-F C242 LGA 1151 Xeon E motherboard", 140m));

        // A bare "LGA 1151" with no chipset names no generation: rejected on
        // BOTH series (ambiguity routes to rejection, never to a guess).
        Assert.Null(Eval("mobo-lga-1151-v1", "LGA 1151 DDR4 ATX motherboard tested working", 60m));
        Assert.Null(Eval("mobo-lga-1151-v2", "LGA 1151 DDR4 ATX motherboard tested working", 60m));

        // Both v1 series share the socket-name query with the v2 series - the
        // generation is local routing, not a different search.
        Assert.Equal(PartsCatalog.SpecFor(S("mobo-lga-1151-v1")).Query,
            PartsCatalog.SpecFor(S("mobo-lga-1151-v2")).Query);
        Assert.Contains("1151", PartsCatalog.SpecFor(S("mobo-lga-1151-v1")).Query);
        Assert.Equal(28, PartsCatalog.SpecFor(S("mobo-lga-1151-v1")).PriceMinUsd);
        Assert.Equal(30, PartsCatalog.SpecFor(S("mobo-lga-1151-v2")).PriceMinUsd);

        // Both stay used-only (unlike x79/x99 which include NEW boards).
        Assert.Null(PartsCatalog.SpecFor(S("mobo-lga-1151-v1")).ConditionIds);
        Assert.Null(PartsCatalog.SpecFor(S("mobo-lga-1151-v2")).ConditionIds);
    }

    /// <summary>The MoboParser socket evidence itself (no filter plumbing):
    /// chipset tokens, ambiguity, and the bare-1151 rejection.</summary>
    [Fact]
    public void Lga1151_Parser_Socket_Evidence()
    {
        static string? SocketOf(string title)
        {
            var p = MoboParser.Parse(title);
            return p.SocketAmbiguous ? "<ambiguous>" : (p.Socket.Length == 0 ? null : p.Socket);
        }

        Assert.Equal("LGA 1151 v1", SocketOf("ASUS Prime H110M-A DDR4 LGA 1151 motherboard"));
        Assert.Equal("LGA 1151 v1", SocketOf("MSI B250M PRO-VDH motherboard"));
        Assert.Equal("LGA 1151 v1", SocketOf("ASUS ROG STRIX Z270-E Gaming motherboard"));
        Assert.Equal("LGA 1151 v1", SocketOf("ASUS Prime Z170-A motherboard"));
        Assert.Equal("LGA 1151 v1", SocketOf("Supermicro X11SSM+-F C236 motherboard"));
        Assert.Equal("LGA 1151 v2", SocketOf("MSI B360M PRO-VDH LGA 1151 motherboard"));
        Assert.Equal("LGA 1151 v2", SocketOf("Gigabyte Z390 Aorus Elite motherboard"));
        Assert.Equal("LGA 1151 v2", SocketOf("ASUS TUF H310M-PLUS R2.0 motherboard"));
        Assert.Equal("LGA 1151 v2", SocketOf("ASRock B365M-HDV motherboard"));
        Assert.Equal("LGA 1151 v2", SocketOf("Supermicro X11SCL-F C242 motherboard"));

        // Bare socket number: no chipset, no generation.
        Assert.Null(SocketOf("LGA 1151 DDR4 ATX motherboard tested"));
        // Both generations' chipsets in one title: ambiguous.
        Assert.Equal("<ambiguous>", SocketOf("MSI B360M vs Gigabyte H110M comparison"));

        // Neighbor sockets never collide with the 1151 chipset tokens.
        Assert.Equal("LGA 1200", SocketOf("MSI MAG B560M Mortar LGA 1200 motherboard"));
        Assert.Equal("LGA 1700", SocketOf("ASUS Prime H610M-E D4 LGA 1700 motherboard"));
        Assert.Equal("LGA 1700", SocketOf("MSI PRO H670M-B DDR4 LGA 1700 motherboard"));
        Assert.Equal("LGA 1700", SocketOf("ASUS Prime H770-Plus LGA 1700 motherboard"));
        Assert.Equal("LGA 1851", SocketOf("ASUS PRIME H810M-A CS LGA 1851 motherboard"));
        Assert.Equal("AM5", SocketOf("ASUS TUF GAMING B850-Plus AM5 motherboard"));
        Assert.Equal("LGA 1155", SocketOf("ASRock Z77 Extreme4 LGA 1155 motherboard"));
        Assert.Equal("LGA 1155", SocketOf("ASUS H61M-K LGA 1155 motherboard"));
        Assert.Equal("LGA 1150", SocketOf("MSI H81M-P33 LGA 1150 motherboard"));
        Assert.Equal("LGA 1150", SocketOf("Gigabyte GA-B85M-D3H LGA 1150 motherboard"));
        Assert.Equal("AM4", SocketOf("MSI B550 Tomahawk AM4 motherboard"));
    }

    [Fact]
    public void Form_Factor_Parsed_And_Tracked()
    {
        var p = Eval("mobo-lga-1200", "MSI MAG B560M Mortar LGA 1200 mATX motherboard working", 72.00m);
        Assert.NotNull(p);
        Assert.Equal("MicroATX", p!.FormFactor);
        var q = Eval("mobo-lga-1700", "ASUS Prime Z690-P ATX motherboard", 118.00m);
        Assert.NotNull(q);
        Assert.Equal("ATX", q!.FormFactor);
        // Unstated form factor still passes (deep verification checks the specifics).
        var r = Eval("mobo-lga-1700", "ASUS Prime Z690-P LGA 1700 motherboard", 118.00m);
        Assert.NotNull(r);
    }

    [Fact]
    public void VerifyMoboItemDetails_Checks_Shield_And_FormFactor()
    {
        // I/O shield "Not Included" in the item specifics -> reject (user spec).
        Assert.NotNull(PartListingFilter.VerifyMoboItemDetails("Motherboards",
            new System.Collections.Generic.Dictionary<string, string> { ["I/O Shield"] = "Not Included" }));
        Assert.Null(PartListingFilter.VerifyMoboItemDetails("Motherboards",
            new System.Collections.Generic.Dictionary<string, string> { ["I/O Shield"] = "Included" }));
        // Form factor in the specifics: ITX/EATX are not tracked yet.
        Assert.NotNull(PartListingFilter.VerifyMoboItemDetails("Motherboards",
            new System.Collections.Generic.Dictionary<string, string> { ["Form Factor"] = "Mini-ITX" }));
        Assert.Null(PartListingFilter.VerifyMoboItemDetails("Motherboards",
            new System.Collections.Generic.Dictionary<string, string> { ["Form Factor"] = "ATX" }));
        // Wrong categories.
        Assert.NotNull(PartListingFilter.VerifyMoboItemDetails("Laptops & Netbooks", new System.Collections.Generic.Dictionary<string, string>()));
        Assert.Null(PartListingFilter.VerifyMoboItemDetails("", new System.Collections.Generic.Dictionary<string, string>()));
    }

    [Fact]
    public void Scam_Prices_Are_Rejected()
    {
        var p = Eval("mobo-lga-1700", "ASUS Prime Z690-P ATX motherboard tested", 4.00m);
        Assert.NotNull(p);
        Assert.NotNull(p!.RejectReason);
    }
}
