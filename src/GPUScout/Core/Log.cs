using System;
using System.IO;

namespace GPUScout.Core;

/// <summary>Simple file + UI logger with an in-memory tail buffer.</summary>
public static class Log
{
    private static readonly object Lock = new();
    private static readonly System.Text.StringBuilder Tail = new();
    private const int TailMax = 6000;

    public static event Action<string>? LineAdded;

    public static string LogDir => Path.Combine(AppSettings.SettingsDir, "logs");

    public static void Info(string msg) => Write("INFO ", msg);
    public static void Warn(string msg) => Write("WARN ", msg);
    public static void Error(string msg) => Write("ERROR", msg);
    public static void Error(string msg, Exception ex) => Write("ERROR", $"{msg}: {ex.Message}\n{Describe(ex)}");

    /// <summary>Full exception chain with stack traces - crash reports need the frames,
    /// the message alone never identifies the faulting line.</summary>
    private static string Describe(Exception ex)
    {
        var sb = new System.Text.StringBuilder();
        for (var e = ex; e != null; e = e.InnerException)
        {
            sb.AppendLine($"  {e.GetType().Name}: {e.Message}");
            if (!string.IsNullOrEmpty(e.StackTrace)) sb.AppendLine(e.StackTrace.TrimEnd());
        }
        return sb.ToString().TrimEnd();
    }

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}";
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                File.AppendAllText(Path.Combine(LogDir, $"gpuscout-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
            }
            catch { /* logging must never crash the app */ }
            Tail.AppendLine(line);
            if (Tail.Length > TailMax * 120) Tail.Remove(0, Tail.Length / 2);
        }
        LineAdded?.Invoke(line);
    }

    public static string GetTail()
    {
        lock (Lock) return Tail.ToString();
    }
}
