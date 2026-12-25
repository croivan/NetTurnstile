using System.Diagnostics;
using System.Net;
using NetTurnstile.Core;

namespace NetTurnstile.Mac;

/// <summary>
/// Reads sent and received byte counts per process from nettop, which is part of macOS and needs no administrator rights.
/// Packet contents are never seen.
/// </summary>
public sealed class NettopSource : ITrafficSource
{
    readonly Lock gate = new();
    Process? nettop;
    volatile bool stopped;

    public event Action<NetEvent>? Traffic;
    public event Action<int>? ProcessExited;
    public event Action<string>? Failed;

    /// <summary>Never raised: macOS does not tell other programs which name an address was looked up for.</summary>
    public event Action<IPAddress, string>? NameResolved { add { } remove { } }

    public void Start() => new Thread(Run) { IsBackground = true, Name = "nettop" }.Start();

    void Run()
    {
        // One reader for all runs of nettop, so a restart continues from the totals known before it.
        var reader = new NettopReader(e => Traffic?.Invoke(e), pid => ProcessExited?.Invoke(pid));
        for (var failures = 0; !stopped;)
        {
            var started = Stopwatch.GetTimestamp();
            string error;
            try { error = ReadUntilItEnds(reader); }
            catch (Exception ex) { error = ex.Message; }
            if (stopped) return;
            // Ending now and then is no problem. Ending at once every time means that it does not work here.
            failures = Stopwatch.GetElapsedTime(started) > TimeSpan.FromMinutes(1) ? 0 : failures + 1;
            if (failures == 5) { Failed?.Invoke(error == "" ? "nettop, the macOS tool this app reads from, keeps closing." : error); return; }
            Thread.Sleep(2000);
        }
    }

    string ReadUntilItEnds(NettopReader reader)
    {
        // -L 0: as CSV, without end. -n: addresses instead of names. -x: plain numbers. One table a second is the default.
        var start = new ProcessStartInfo("/usr/bin/nettop", ["-L", "0", "-n", "-x", "-s", "1", "-J", "bytes_in,bytes_out"])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false,
        };
        start.Environment["NSUnbufferedIO"] = "YES"; // or the tables would arrive in bursts
        start.Environment["LC_ALL"] = "en_US.UTF-8";
        using var process = new Process { StartInfo = start };
        var error = "";
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) error = e.Data.Trim(); };
        lock (gate)
        {
            if (stopped) return "";
            process.Start();
            nettop = process;
        }
        process.BeginErrorReadLine();
        try { while (process.StandardOutput.ReadLine() is { } line) reader.Read(line); }
        finally
        {
            lock (gate) nettop = null;
            if (!process.HasExited) process.Kill();
        }
        process.WaitForExit();
        return error;
    }

    public void Dispose()
    {
        stopped = true;
        lock (gate)
            if (nettop is { HasExited: false }) nettop.Kill();
    }
}
