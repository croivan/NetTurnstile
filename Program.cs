using System.Text.Json;
using NetTurnstile.Core;
using NetTurnstile.Windows;

namespace NetTurnstile;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--selftest", var outFile, var seconds]) return SelfTest(outFile, int.Parse(seconds));

        using var mutex = new Mutex(true, "NetTurnstile-single-instance", out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "NetTurnstile-show-window");
        if (!first) { show.Set(); return 0; } // bring the running copy to the front
        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var form = new MainForm(args.Contains("--tray"));
        var wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => { if (form.IsHandleCreated) form.BeginInvoke(form.ShowWindow); }, null, -1, false);
        Application.Run(form);
        wait.Unregister(null);
        return 0;
    }

    /// <summary>Collects traffic without a window and writes the result to a file.</summary>
    static int SelfTest(string outFile, int seconds)
    {
        var monitor = new TrafficMonitor(new WindowsAppResolver(), Path.GetTempPath());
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
