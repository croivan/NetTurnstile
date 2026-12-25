using System.Diagnostics;
using System.Text.Json;
using NetTurnstile.Core;
using NetTurnstile.Windows;

namespace NetTurnstile;

static class Program
{
    internal static string DataDir { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetTurnstile");

    /// <summary>
    /// A Debug build started with NETTURNSTILE_TEST_COPY set runs next to the installed copy, for UI tests:
    /// under its own name and without measuring, so it needs no administrator rights and stops nothing.
    /// </summary>
    internal static bool TestCopy =>
#if DEBUG
        Environment.GetEnvironmentVariable("NETTURNSTILE_TEST_COPY") is not null;
#else
        false;
#endif

    [STAThread]
    static int Main(string[] args)
    {
        // --data <folder> keeps settings and history somewhere else, for testing or a portable copy.
        var at = Array.IndexOf(args, "--data");
        if (at >= 0 && at + 1 < args.Length)
        {
            DataDir = Path.GetFullPath(args[at + 1]);
            args = [.. args[..at], .. args[(at + 2)..]];
        }
        if (args is ["--selftest", var outFile, var seconds]) return SelfTest(outFile, int.Parse(seconds));
        if (args is ["--export", var csv]) return Export(csv);
        if (args is ["--cleanup"]) return Cleanup();

        var name = "NetTurnstile";
#if DEBUG
        if (TestCopy) name += "-test";
#endif
        using var mutex = new Mutex(true, name + "-single-instance", out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show-window");
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-quit");
        if (args.Contains("--quit")) return first ? 0 : StopRunningCopy(mutex, quit);
        if (!first) { show.Set(); return 0; } // bring the running copy to the front

        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var form = new MainForm(args.Contains("--tray"));
        void OnUi(Action work) { if (form.IsHandleCreated) form.BeginInvoke(work); }
        var waitShow = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => OnUi(form.ShowWindow), null, -1, false);
        var waitQuit = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => OnUi(form.Quit), null, -1, false);
        Application.Run(form);
        waitShow.Unregister(null);
        waitQuit.Unregister(null);
        mutex.ReleaseMutex();
        return 0;
    }

    /// <summary>Asks the running copy to save and exit, and waits until it has. Used before an update.</summary>
    static int StopRunningCopy(Mutex mutex, EventWaitHandle quit)
    {
        quit.Set();
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(15))) return 1; }
        catch (AbandonedMutexException) { } // it ended without releasing, which still means it is gone
        mutex.ReleaseMutex();
        // Its files stay locked until the process itself is gone, and an update has to replace them.
        using var self = Process.GetCurrentProcess();
        foreach (var other in Process.GetProcessesByName(self.ProcessName))
            using (other)
                if (other.Id != self.Id && other.SessionId == self.SessionId) other.WaitForExit(10000);
        return 0;
    }

    /// <summary>
    /// Removes what would otherwise outlive the app: its firewall rules and its startup task.
    /// The uninstaller runs this, so nothing stays blocked by a program that is no longer there.
    /// </summary>
    static int Cleanup()
    {
        try
        {
            var blocker = new FirewallBlocker();
            foreach (var rule in blocker.List()) blocker.Unblock(rule.Id);
            Autostart.Set(false);
            return 0;
        }
        catch (Exception) { return 1; } // no window to report to; the exit code tells the uninstaller
    }

    /// <summary>Writes the saved usage history to a CSV file without opening a window.</summary>
    static int Export(string file)
    {
        var monitor = new TrafficMonitor(new WindowsAppResolver(), new UsageStore(DataDir), DataDir, TimeProvider.System);
        monitor.Load();
        monitor.ExportCsv(file);
        return 0;
    }

    /// <summary>Collects traffic without a window and writes the result to a file.</summary>
    static int SelfTest(string outFile, int seconds)
    {
        var temp = Path.GetTempPath();
        var monitor = new TrafficMonitor(new WindowsAppResolver(), new UsageStore(temp), temp, TimeProvider.System);
        using var source = new EtwTrafficSource();
        source.Traffic += monitor.OnTraffic; source.NameResolved += monitor.OnName; source.ProcessExited += monitor.OnExit;
        source.Start();
        for (var i = 0; i < seconds; i++) { Thread.Sleep(1000); monitor.Tick(); }
        var all = JsonSerializer.SerializeToElement(monitor.Snapshot(null, [], true));
        var top = all.GetProperty("apps").EnumerateArray().OrderByDescending(a => a.GetProperty("todayDown").GetInt64()).FirstOrDefault();
        var id = top.ValueKind == JsonValueKind.Object ? top.GetProperty("id").GetString() : null;
        File.WriteAllText(outFile, JsonSerializer.Serialize(monitor.Snapshot(id, [], true), new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
