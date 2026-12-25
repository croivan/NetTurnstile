using System.Text.Json;
using NetTurnstile.Core;

namespace NetTurnstile.Mac;

static class Program
{
    internal static string DataDir { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Application Support/NetTurnstile");

    /// <summary>A path from the command line. A Mac app starts inside its own bundle, so the shell's folder comes from PWD.</summary>
    static string FullPath(string path) => Path.GetFullPath(path, Environment.GetEnvironmentVariable("PWD") is { } from && Path.IsPathFullyQualified(from) ? from : Environment.CurrentDirectory);

    static int Main(string[] args)
    {
        // --data <folder> keeps settings and history somewhere else, for testing.
        var at = Array.IndexOf(args, "--data");
        if (at >= 0 && at + 1 < args.Length)
        {
            DataDir = FullPath(args[at + 1]);
            args = [.. args[..at], .. args[(at + 2)..]];
        }
        NSApplication.Init();
        // Icons are drawn on the thread the traffic arrives on, which AppKit allows for images but the check does not know.
        NSApplication.CheckForIllegalCrossThreadCalls = false;
        if (args is ["--selftest", var outFile, var seconds]) return SelfTest(FullPath(outFile), int.Parse(seconds));
        if (args is ["--export", var csv]) return Export(FullPath(csv));

        // Finder brings a running app to the front by itself; this is for a second start by other means.
        if (at < 0 && NSRunningApplication.GetRunningApplications(NSBundle.MainBundle.BundleIdentifier ?? "").FirstOrDefault(a => a.ProcessIdentifier != Environment.ProcessId) is { } other)
        {
            other.Activate(NSApplicationActivationOptions.ActivateAllWindows);
            return 0;
        }
        var app = NSApplication.SharedApplication;
        var window = new AppDelegate(args.Contains("--tray"));
        app.Delegate = window;
        app.Run();
        GC.KeepAlive(window); // the app itself only holds a weak reference to it
        return 0;
    }

    /// <summary>Writes the saved usage history to a CSV file without opening a window.</summary>
    static int Export(string file)
    {
        var monitor = new TrafficMonitor(new MacAppResolver(), new UsageStore(DataDir), DataDir, TimeProvider.System);
        monitor.Load();
        monitor.ExportCsv(file);
        return 0;
    }

    /// <summary>Collects traffic without a window and writes the result to a file.</summary>
    static int SelfTest(string outFile, int seconds)
    {
        var temp = Directory.CreateTempSubdirectory("netturnstile-").FullName;
        var monitor = new TrafficMonitor(new MacAppResolver(), new UsageStore(temp), temp, TimeProvider.System);
        using var source = new NettopSource();
        source.Traffic += monitor.OnTraffic; source.ProcessExited += monitor.OnExit;
        source.Failed += m => { Console.Error.WriteLine(m); Environment.Exit(1); };
        source.Start();
        for (var i = 0; i < seconds; i++) { Thread.Sleep(1000); monitor.Tick(); }
        var all = JsonSerializer.SerializeToElement(monitor.Snapshot(null, [], true));
        // Every app with its connections, so that a test can look for one in particular.
        var apps = all.GetProperty("apps").EnumerateArray().Select(a => JsonSerializer.SerializeToElement(monitor.Snapshot(a.GetProperty("id").GetString(), [], false)))
            .Select(s => new { app = s.GetProperty("apps").EnumerateArray().First(a => a.GetProperty("id").GetString() == s.GetProperty("expanded").GetString()), conns = s.GetProperty("conns") });
        File.WriteAllText(outFile, JsonSerializer.Serialize(new { apps, chart = all.GetProperty("chart") }, new JsonSerializerOptions { WriteIndented = true }));
        Directory.Delete(temp, true);
        return 0;
    }
}
