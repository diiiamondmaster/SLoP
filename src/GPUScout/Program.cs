using System;
using System.Linq;
using System.Threading;
using Avalonia;

namespace GPUScout;

public static class StartupOptions
{
    public static bool StartToTray;
    public static bool StartMinimized;
    public static bool Demo;
    public static string? ScreenshotDir;
}

internal static class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i].ToLowerInvariant().TrimStart('-', '/');
            switch (a)
            {
                case "tray": StartupOptions.StartToTray = true; break;
                case "minimized": StartupOptions.StartMinimized = true; break;
                case "demo": StartupOptions.Demo = true; break;
                case "shots":
                    if (i + 1 < args.Length) StartupOptions.ScreenshotDir = args[i + 1];
                    break;
            }
        }

        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
        {
            _singleInstanceMutex = new Mutex(true, @"Global\GPUScout-2F7A1C", out var isNew);
            if (!isNew)
            {
                // An instance is already running; it lives in the tray or taskbar - just exit quietly.
                return;
            }
        }

        try
        {
            // Crash forensics (v1.6): an unhandled exception anywhere - UI thread,
            // background task, finalizer thread - is written to the daily log file
            // BEFORE the process dies, so "it just crashes" reports come with a stack.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                GPUScout.Core.Log.Error("UNHANDLED crash (CLR is terminating: " + e.IsTerminating + ")",
                    e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "?"));
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                GPUScout.Core.Log.Error("Unobserved task exception", e.Exception);
                e.SetObserved();
            };
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
