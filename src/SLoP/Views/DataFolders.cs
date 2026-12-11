using System.IO;
using SLoP.Core;

namespace SLoP.Views;

/// <summary>v7.9 (UI-45): the real data folders. The window footer, the Settings
/// data card and the update dialog all printed "%APPDATA%\SLoP", a path that
/// exists on Windows only - on Linux and macOS the owner was pointed at a folder
/// that is not there.</summary>
internal static class DataFolders
{
    /// <summary>Settings, database and logs.</summary>
    public static string Root => AppSettings.SettingsDir;

    /// <summary>Database backups: "Back up database now" and the copy written
    /// before a price-history reset.</summary>
    public static string Backups => Path.Combine(AppSettings.SettingsDir, "backups");

    /// <summary>What the updater did, step by step.</summary>
    public static string UpdateLog => Path.Combine(AppSettings.SettingsDir, "logs", "update.log");
}
