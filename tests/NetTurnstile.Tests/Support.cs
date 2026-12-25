using System.Net;

namespace NetTurnstile.Tests;

/// <summary>A clock the test moves by hand. Local time is two hours ahead of UTC, so a mix-up of the two shows.</summary>
sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(2);

    DateTimeOffset now = start.ToUniversalTime();

    /// <summary>Starts at the given local time.</summary>
    public static TestClock At(int year, int month, int day, int hour, int minute = 0) =>
        new(new DateTimeOffset(year, month, day, hour, minute, 0, Offset));

    public override DateTimeOffset GetUtcNow() => now;
    public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("test", Offset, "test", "test");

    public DateOnly Today => DateOnly.FromDateTime(GetLocalNow().DateTime);
    public long Seconds => now.ToUnixTimeSeconds();
    public void Advance(TimeSpan by) => now += by;
}

/// <summary>Stands in for Windows: process 0 is the system, any other number is a program of its own.</summary>
sealed class FakeApps : IAppResolver
{
    public static string IdOf(int pid) => $@"c:\apps\app{pid}.exe";

    /// <summary>Which program a process number belongs to, when it is not the program of the same number.</summary>
    public Dictionary<int, int> Programs { get; } = [];

    public AppInfo Resolve(int pid)
    {
        if (pid == 0) return new AppInfo("system", "Windows (system)", "", null, "Part of Windows");
        var program = Programs.GetValueOrDefault(pid, pid);
        return new AppInfo(IdOf(program), $"App {program}", $@"C:\Apps\App{program}.exe", null, null);
    }

    public AppInfo FromSaved(string id, string name, string path) => new(id, name, path, null, null);
}

/// <summary>A folder of its own for each test, removed afterwards.</summary>
public abstract class InFolder : IDisposable
{
    protected string Dir { get; } = Path.Combine(Path.GetTempPath(), "NetTurnstile.Tests", Guid.NewGuid().ToString("N"));

    internal FakeApps Apps { get; } = new();

    protected InFolder() => Directory.CreateDirectory(Dir);

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch (IOException) { } // left for the system's own cleanup of the temp folder
        GC.SuppressFinalize(this);
    }

    protected string[] Files(string pattern) => [.. Directory.GetFiles(Dir, pattern).Select(Path.GetFileName).Order()!];

    internal TrafficMonitor Monitor(TestClock clock, bool keepConnections = true)
    {
        var monitor = new TrafficMonitor(Apps, new UsageStore(Dir), Dir, clock) { KeepConnections = keepConnections };
        monitor.Load();
        return monitor;
    }
}

static class Send
{
    public static void Down(this TrafficMonitor m, int pid, string ip, int bytes, int port = 443, bool udp = false) =>
        m.OnTraffic(new NetEvent(pid, IPAddress.Parse(ip), port, udp, true, bytes));

    public static void Up(this TrafficMonitor m, int pid, string ip, int bytes, int port = 443, bool udp = false) =>
        m.OnTraffic(new NetEvent(pid, IPAddress.Parse(ip), port, udp, false, bytes));

    public static void Name(this TrafficMonitor m, string ip, string host) => m.OnName(IPAddress.Parse(ip), host);

    /// <summary>Lets the given time pass the way the app does: one tick a second.</summary>
    public static void Run(this TrafficMonitor m, TestClock clock, TimeSpan time)
    {
        for (var i = 0; i < (int)time.TotalSeconds; i++) { clock.Advance(TimeSpan.FromSeconds(1)); m.Tick(); }
    }
}
