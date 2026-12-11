using System;
using System.Globalization;
using System.Linq;

namespace SLoP.Views;

/// <summary>v7.9 (UI-07): the fixed-times schedule presets as pure functions, so the
/// times a preset button writes can be tested without rendering the page. The old
/// "Every 2h (8-22)" preset was built as 8 + i * 2 - 2 for i = 4..11, which gave
/// 14:00, 16:00 ... 28:00: the label promised 08:00 to 22:00, and the three times
/// past midnight do not exist on a clock - AppSettings.SanitizeTimes dropped them,
/// so the schedule silently started at 14:00 and had no morning scans at all.</summary>
internal static class ScanPresets
{
    /// <summary>"Every 3h": 00:00, 03:00 ... 21:00.</summary>
    public static string[] Every3h() => Hours(0, 24, 3);

    /// <summary>"Every 2h (8-22)": 08:00, 10:00 ... 22:00.</summary>
    public static string[] Every2hDay() => Hours(8, 24, 2);

    /// <summary>"4x daily": 09:00, 13:00, 17:00, 21:00.</summary>
    public static string[] FourDaily() => new[] { "09:00", "13:00", "17:00", "21:00" };

    /// <summary>"Hourly": every hour of the day.</summary>
    public static string[] Hourly() => Hours(0, 24, 1);

    /// <summary>Every `step` hours from `first` (inclusive) up to, not including,
    /// `endExclusive` - both whole hours of one day.</summary>
    private static string[] Hours(int first, int endExclusive, int step) =>
        Enumerable.Range(0, (endExclusive - first + step - 1) / step)
            .Select(i => $"{first + i * step:D2}:00")
            .ToArray();

    /// <summary>True when the text is a wall-clock time of day (HH:mm, 00:00 to
    /// 23:59) read with the invariant culture. A preset is checked with this before
    /// it is saved: one that ever produced "24:00" or later must be refused, not
    /// silently shortened.</summary>
    public static bool IsTimeOfDay(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var ts)
            && ts >= TimeSpan.Zero
            && ts < TimeSpan.FromDays(1);
    }
}
