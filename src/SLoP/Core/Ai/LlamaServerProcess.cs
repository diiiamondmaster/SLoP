using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Ai;

/// <summary>
/// v7.0: one llama-server child process bound to 127.0.0.1 on a free port, with
/// a random per-run API key (a web page in the browser cannot talk to the local
/// model), the web UI and slot monitor switched off, and stdout/stderr captured
/// for startup failures. The process is killed with its whole tree on stop.
/// </summary>
public sealed class LlamaServerProcess : IDisposable
{
    private Process? _proc;
    private readonly StringBuilder _log = new();
    private readonly object _logLock = new();
    private string _logPath = "";

    public int Port { get; private set; }
    public string Endpoint { get; private set; } = "";
    public string ApiKey { get; private set; } = "";
    public bool IsRunning
    {
        get
        {
            try { return _proc is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>The exact llama-server command line. Public + pure so the
    /// tests can pin it (the grammar flag, the localhost bind, the API key and
    /// the optional --reasoning off for hybrid-thinking Qwen3-family models).</summary>
    public static IReadOnlyList<string> BuildArguments(
        string modelPath,
        string? mmprojPath,
        string schemaPath,
        int port,
        int contextSize,
        int threads,
        string apiKey,
        bool disableThinking)
    {
        var args = new List<string>
        {
            "-m", modelPath,
        };
        if (!string.IsNullOrEmpty(mmprojPath))
            args.AddRange(new[] { "--mmproj", mmprojPath });
        args.AddRange(new[]
        {
            "--host", "127.0.0.1",
            "--port", port.ToString(CultureInfo.InvariantCulture),
            "-c", contextSize.ToString(CultureInfo.InvariantCulture),
            "-t", threads.ToString(CultureInfo.InvariantCulture),
            "-jf", schemaPath,
            "--api-key", apiKey,
            "--no-webui",
            "--no-slots",
        });
        if (disableThinking)
            args.AddRange(new[] { "--reasoning", "off" });
        return args;
    }

    public async Task StartAsync(
        string exePath,
        string modelPath,
        string? mmprojPath,
        string schemaPath,
        int contextSize,
        int threads,
        string logPath,
        CancellationToken ct,
        bool disableThinking = false)
    {
        Stop();

        if (!File.Exists(exePath))
            throw new FileNotFoundException("llama-server binary is missing.", exePath);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("AI model is missing.", modelPath);

        Port = FreeTcpPort();
        ApiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _logPath = logPath;
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        lock (_logLock) _log.Clear();

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in BuildArguments(modelPath, mmprojPath, schemaPath, Port,
                     contextSize, threads, ApiKey, disableThinking))
            psi.ArgumentList.Add(a);

        _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _proc.OutputDataReceived += (_, e) => AppendLog(e.Data);
        _proc.ErrorDataReceived += (_, e) => AppendLog(e.Data);

        try
        {
            _proc.Start();
            _proc.BeginOutputReadLine();
            _proc.BeginErrorReadLine();

            var deadline = DateTime.UtcNow.AddSeconds(180);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (_proc.HasExited)
                    throw new InvalidOperationException(
                        "llama-server exited during startup: " + TailLog());
                try
                {
                    using var req = new HttpRequestMessage(
                        HttpMethod.Get, $"http://127.0.0.1:{Port}/health");
                    using var resp = await http.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        Endpoint = $"http://127.0.0.1:{Port}/v1";
                        return;
                    }
                }
                catch (HttpRequestException) { /* still loading */ }
                catch (TaskCanceledException) { /* timeout - still loading */ }
                await Task.Delay(250, ct);
            }

            throw new TimeoutException(
                "llama-server did not become healthy within 180 s: " + TailLog());
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        try
        {
            if (_proc is { HasExited: false })
            {
                _proc.Kill(entireProcessTree: true);
                _proc.WaitForExit(5000);
            }
        }
        catch { /* already gone */ }

        if (_proc != null)
        {
            try { _proc.Dispose(); } catch { }
            _proc = null;
        }

        try
        {
            if (_logPath.Length > 0 && _log.Length > 0)
                File.WriteAllText(_logPath, _log.ToString());
        }
        catch { /* diagnostics only */ }
    }

    public string TailLog(int maxChars = 2000)
    {
        lock (_logLock)
        {
            if (_log.Length <= maxChars) return _log.ToString();
            return _log.ToString()[^maxChars..];
        }
    }

    private void AppendLog(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        lock (_logLock)
        {
            if (_log.Length < 65536)
                _log.AppendLine(line);
        }
    }

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    public void Dispose() => Stop();
}
