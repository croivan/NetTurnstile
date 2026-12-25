using System.Net;
using System.Text.Json;

namespace NetTurnstile.Tests;

/// <summary>Rates, totals and connections as the window gets them.</summary>
public class TrafficMonitorTests : InFolder
{
    const int Me = 100, Other = 200;
    static readonly string App = FakeApps.IdOf(Me), OtherApp = FakeApps.IdOf(Other);

    readonly TestClock clock = TestClock.At(2026, 3, 10, 14, 30);

    static JsonElement Snapshot(TrafficMonitor m, string? expanded = null, bool fullChart = false, bool byCountry = false) =>
        JsonSerializer.SerializeToElement(m.Snapshot(expanded, [], fullChart, byCountry));

    static JsonElement AppIn(JsonElement snapshot, string id) =>
        snapshot.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == id);

    [Fact]
    public void The_rate_is_what_arrived_during_the_last_full_second()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 3000);
        m.Up(Me, "203.0.113.1", 500);
        m.Down(Other, "203.0.113.2", 40);
        Assert.Equal((0, 0), m.Speed); // the second is not over yet

        m.Run(clock, TimeSpan.FromSeconds(1));
        Assert.Equal((3040, 500), m.Speed);
        var app = AppIn(Snapshot(m), App);
        Assert.Equal((3000, 500, 3000, 500), (app.GetProperty("down").GetInt64(), app.GetProperty("up").GetInt64(), app.GetProperty("todayDown").GetInt64(), app.GetProperty("todayUp").GetInt64()));

        m.Run(clock, TimeSpan.FromSeconds(1));
        Assert.Equal((0, 0), m.Speed);
        app = AppIn(Snapshot(m), App);
        Assert.Equal((0, 3000), (app.GetProperty("down").GetInt64(), app.GetProperty("todayDown").GetInt64())); // the total stays
    }

    [Fact]
    public void The_chart_gets_one_point_a_second_and_keeps_an_hour()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 3000);
        m.Run(clock, TimeSpan.FromSeconds(2));

        var chart = Snapshot(m, fullChart: true).GetProperty("chart");
        Assert.Equal(2, chart.GetArrayLength());
        Assert.Equal([clock.Seconds - 1, 3000, 0], chart[0].EnumerateArray().Select(v => v.GetInt64()));
        Assert.Equal([clock.Seconds, 0, 0], chart[1].EnumerateArray().Select(v => v.GetInt64()));
        Assert.Equal(1, Snapshot(m).GetProperty("chart").GetArrayLength()); // only the newest point unless all are asked for

        m.Run(clock, TimeSpan.FromSeconds(3700));
        Assert.Equal(3600, Snapshot(m, fullChart: true).GetProperty("chart").GetArrayLength());
    }

    [Fact]
    public void A_new_app_is_announced_once_ever()
    {
        var m = Monitor(clock);
        var announced = new List<string>();
        m.NewApp += announced.Add;

        m.Down(Me, "203.0.113.1", 1);
        m.Down(Me, "203.0.113.2", 1);
        m.Down(0, "203.0.113.1", 1); // Windows itself has no program file and is never announced
        Assert.Equal(["App 100"], announced);

        m.Save();
        var again = Monitor(clock);
        again.NewApp += announced.Add;
        again.Down(Me, "203.0.113.1", 1);
        again.Down(Other, "203.0.113.1", 1);
        Assert.Equal(["App 100", "App 200"], announced);
    }

    [Fact]
    public void A_damaged_list_of_known_apps_is_started_over()
    {
        File.WriteAllText(Path.Combine(Dir, "known-apps.json"), "not json");
        var m = Monitor(clock);
        var announced = new List<string>();
        m.NewApp += announced.Add;

        m.Down(Me, "203.0.113.1", 1);

        Assert.Equal(["App 100"], announced);
    }

    [Fact]
    public void A_process_number_is_forgotten_shortly_after_the_process_ends()
    {
        var m = Monitor(clock);
        m.Down(7, "203.0.113.1", 100);
        m.OnExit(7);

        m.Run(clock, TimeSpan.FromSeconds(5));
        Apps.Programs[7] = 8; // Windows hands the number to another program
        m.Down(7, "203.0.113.1", 1); // late events of the old process still count for it
        Assert.Equal(101, AppIn(Snapshot(m), FakeApps.IdOf(7)).GetProperty("todayDown").GetInt64());

        m.Run(clock, TimeSpan.FromSeconds(11));
        m.Down(7, "203.0.113.1", 30);
        var snapshot = Snapshot(m);
        Assert.Equal(101, AppIn(snapshot, FakeApps.IdOf(7)).GetProperty("todayDown").GetInt64());
        Assert.Equal(30, AppIn(snapshot, FakeApps.IdOf(8)).GetProperty("todayDown").GetInt64());
    }

    [Fact]
    public void A_quiet_connection_drops_off_the_list_after_five_minutes()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 100);
        m.Down(Me, "203.0.113.2", 100);

        m.Run(clock, TimeSpan.FromMinutes(4));
        m.Down(Me, "203.0.113.2", 1);
        Assert.Equal(2, AppIn(Snapshot(m), App).GetProperty("conns").GetInt32());

        m.Run(clock, TimeSpan.FromMinutes(2));
        var app = AppIn(Snapshot(m), App);
        Assert.Equal(1, app.GetProperty("conns").GetInt32());
        Assert.Equal(201, app.GetProperty("todayDown").GetInt64()); // the app and its total stay
    }

    [Fact]
    public void The_connections_of_the_opened_app_come_with_name_protocol_and_country()
    {
        var m = Monitor(clock);
        m.Locate = ip => ip.ToString() == "203.0.113.1" ? "IS" : null;
        m.Name("203.0.113.1", "a.example");
        m.Down(Me, "203.0.113.1", 900);
        m.Up(Me, "203.0.113.1", 100);
        m.Down(Me, "198.51.100.9", 5, port: 53, udp: true);
        m.Down(Other, "203.0.113.1", 1);
        m.Run(clock, TimeSpan.FromSeconds(1));

        Assert.Equal(JsonValueKind.Null, Snapshot(m).GetProperty("conns").ValueKind); // no app opened: no list
        var conns = Snapshot(m, App).GetProperty("conns");
        Assert.Equal(2, conns.GetArrayLength()); // the largest first
        Assert.Equal(("203.0.113.1", "a.example", 443, "TCP", 900, 100, 1000, "IS"),
            (conns[0].GetProperty("ip").GetString(), conns[0].GetProperty("host").GetString(), conns[0].GetProperty("port").GetInt32(), conns[0].GetProperty("proto").GetString(),
             conns[0].GetProperty("down").GetInt32(), conns[0].GetProperty("up").GetInt32(), conns[0].GetProperty("total").GetInt32(), conns[0].GetProperty("country").GetString()));
        Assert.Equal(("198.51.100.9", null, 53, "UDP", null),
            (conns[1].GetProperty("ip").GetString(), conns[1].GetProperty("host").GetString(), conns[1].GetProperty("port").GetInt32(), conns[1].GetProperty("proto").GetString(), conns[1].GetProperty("country").GetString()));
    }

    [Fact]
    public void Connections_are_summed_up_per_country()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 900);
        Assert.Equal(JsonValueKind.Null, Snapshot(m, byCountry: true).GetProperty("countries").ValueKind); // no country data yet

        m.Locate = ip => ip.ToString().StartsWith("203.") ? "IS" : null;
        m.Down(Me, "203.0.113.2", 50);
        m.Down(Other, "203.0.113.1", 2000);
        m.Down(Other, "198.51.100.9", 5);
        m.Run(clock, TimeSpan.FromSeconds(1));

        var countries = Snapshot(m, byCountry: true).GetProperty("countries").EnumerateArray().ToDictionary(c => c.GetProperty("code").GetString()!);
        Assert.Equal(["", "IS"], countries.Keys.Order());
        var iceland = countries["IS"];
        Assert.Equal((3, 2950, 2), (iceland.GetProperty("conns").GetInt32(), iceland.GetProperty("down").GetInt32(), iceland.GetProperty("appCount").GetInt32()));
        Assert.Equal(["App 200", "App 100"], iceland.GetProperty("apps").EnumerateArray().Select(a => a.GetString())); // the app with the most traffic first
        Assert.Equal(1, countries[""].GetProperty("conns").GetInt32()); // addresses no country is known for
    }

    [Fact]
    public void An_icon_is_sent_once_per_app()
    {
        var m = new TrafficMonitor(new WithIcons(), new UsageStore(Dir), Dir, clock);
        m.Down(Me, "203.0.113.1", 1);
        var sent = new HashSet<string>();

        var first = JsonSerializer.SerializeToElement(m.Snapshot(null, sent, false));
        var second = JsonSerializer.SerializeToElement(m.Snapshot(null, sent, false));

        Assert.Equal("icon", AppIn(first, App).GetProperty("icon").GetString());
        Assert.Equal(JsonValueKind.Null, AppIn(second, App).GetProperty("icon").ValueKind);
    }

    sealed class WithIcons : IAppResolver
    {
        public AppInfo Resolve(int pid) => new(FakeApps.IdOf(pid), $"App {pid}", $@"C:\Apps\App{pid}.exe", "icon", null);
        public AppInfo FromSaved(string id, string name, string path) => new(id, name, path, "icon", null);
    }

    [Fact]
    public void Todays_totals_survive_a_restart()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1000);
        m.Up(Me, "203.0.113.1", 10);
        m.Save();

        var again = Monitor(clock);
        again.Down(Me, "203.0.113.1", 5);

        var app = AppIn(Snapshot(again), App);
        Assert.Equal((1005, 10), (app.GetProperty("todayDown").GetInt64(), app.GetProperty("todayUp").GetInt64()));
        Assert.Equal("App 100", again.Find(App)?.Name);
        Assert.Null(again.Find(OtherApp));
    }

    [Fact]
    public void The_history_adds_the_saved_days_to_today()
    {
        var store = new UsageStore(Dir);
        store.Write(clock.Today.AddDays(-1), new() { [App] = new Usage("Old name", @"C:\Apps\App100.exe", 100, 10), [OtherApp] = new Usage("App 200", @"C:\Apps\App200.exe", 7, 0) });
        store.Write(clock.Today.AddDays(-3), new() { [App] = new Usage("Older name", @"C:\Apps\App100.exe", 30, 3) });
        store.Write(clock.Today.AddDays(-8), new() { [App] = new Usage("Ancient", @"C:\Apps\App100.exe", 9999, 9999) });
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1000);

        var week = m.History(7);

        Assert.Equal(7, week.Days.Count);
        Assert.Equal(clock.Today.AddDays(-6), week.Days[0].Date); // oldest first, days without a file included
        Assert.Equal([0, 0, 0, 30, 0, 107, 1000], week.Days.Select(d => d.Down));
        Assert.Equal(new Usage("App 100", @"C:\Apps\App100.exe", 1130, 13), week.Apps[App]); // the newest name wins
        Assert.Equal(7, week.Apps[OtherApp].Down);
    }

    [Fact]
    public void Export_writes_every_saved_day_and_today()
    {
        var store = new UsageStore(Dir);
        store.Write(clock.Today.AddDays(-40), new() { [App] = new Usage("App 100", @"C:\Apps\App100.exe", 100, 10) });
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1000);
        var file = Path.Combine(Dir, "out.csv");

        Assert.Equal(2, m.ExportCsv(file));

        Assert.Equal(
        [
            "Date,App,Path,Download (bytes),Upload (bytes),Total (bytes)",
            @"2026-01-29,App 100,C:\Apps\App100.exe,100,10,110",
            @"2026-03-10,App 100,C:\Apps\App100.exe,1000,0,1000",
        ], File.ReadAllLines(file));
    }

    [Fact]
    public void Pruning_deletes_only_days_older_than_asked()
    {
        var store = new UsageStore(Dir);
        foreach (var ago in new[] { 1, 5, 6, 30 }) store.Write(clock.Today.AddDays(-ago), new() { [App] = new Usage("App", "", 1, 1) });
        var m = Monitor(clock);

        Assert.Equal(0, m.Prune(0)); // zero keeps everything
        Assert.Equal(4, Files("usage-*").Length);

        Assert.Equal(2, m.Prune(5));
        Assert.Equal(["usage-2026-03-05.json", "usage-2026-03-09.json"], Files("usage-*"));
    }
}
