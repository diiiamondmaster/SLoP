using System;
using System.Runtime.InteropServices;

namespace GPUScout.Core;

/// <summary>Windows "run at startup" support (HKCU Run key). No-ops on other operating systems.</summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GPUScout";

    public static bool IsSupported => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public static bool IsEnabled()
    {
        if (!IsSupported) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
        catch { return false; }
    }

    /// <summary>Registers or unregisters the app to start with Windows.</summary>
    public static void SetEnabled(bool enabled, StartMode mode)
    {
        if (!IsSupported) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (key == null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                var arg = mode switch
                {
                    StartMode.Tray => " /tray",
                    StartMode.Minimized => " /minimized",
                    _ => "",
                };
                key.SetValue(ValueName, $"\"{exe}\"{arg}");
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update startup registration", ex);
        }
    }
}
