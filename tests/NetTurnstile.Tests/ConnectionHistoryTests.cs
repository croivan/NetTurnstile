using System.Text.Json;

namespace NetTurnstile.Tests;

/// <summary>Which servers each app talked to: kept per day, grouped by server name.</summary>
public class ConnectionHistoryTests : InFolder
{
    const int Me = 100, Other = 200, Udp = 0x10000;
    static readonly string App = FakeApps.IdOf(Me), OtherApp = FakeApps.IdOf(Other);

    readonly TestClock clock = TestClock.At(2026, 3, 10, 14, 30);

    static Seen Find(IEnumerable<Seen> list, string host) => list.Single(s => s.Host == host);

    string DayFile(int daysAgo) => Path.Combine(Dir, $"conns-{clock.Today.AddDays(-daysAgo):yyyy-MM-dd}.json");

    void SaveDay(int daysAgo, string app, params Seen[] servers) =>
        File.WriteAllText(DayFile(daysAgo), JsonSerializer.Serialize(new Dictionary<string, Seen[]> { [app] = servers }));

    [Fact]
    public void Switched_off_nothing_is_remembered_or_written()
    {
        var m = Monitor(clock, keepConnections: false);
        m.Down(Me, "203.0.113.1", 1000);
        m.SaveConnections();

        Assert.Empty(m.Connections(App, 0, 1));
        Assert.Empty(Files("conns-*"));
    }

    [Fact]
    public void Addresses_with_the_same_name_are_one_server()
    {
        var m = Monitor(clock);
        m.Name("203.0.113.1", "a.example");
        m.Name("203.0.113.2", "A.Example");
        m.Down(Me, "203.0.113.1", 1000);
        m.Up(Me, "203.0.113.1", 200);
        m.Down(Me, "203.0.113.2", 50, udp: true);

        var a = Assert.Single(m.Connections(App, 0, 1));
        Assert.Equal("a.example", a.Host);
        Assert.Equal((1050, 200), (a.Down, a.Up));
        Assert.Equal("203.0.113.2", a.Ip); // the newest address
        Assert.Equal([443, 443 + Udp], a.Ports);
    }

    [Fact]
    public void Without_a_name_the_address_stands_in()
    {
        var m = Monitor(clock);
        m.Down(Me, "198.51.100.9", 7, port: 8443);

        var s = Assert.Single(m.Connections(App, 0, 1));
        Assert.Equal(("198.51.100.9", "198.51.100.9", 7L), (s.Host, s.Ip, s.Down));
        Assert.Equal([8443], s.Ports);
    }

    [Fact]
    public void First_and_last_seen_and_the_hours_follow_the_clock()
    {
        var m = Monitor(clock);
        var first = clock.Seconds;
        m.Down(Me, "203.0.113.1", 1);
        m.Run(clock, TimeSpan.FromMinutes(100)); // 14:30 → 16:10 local
        m.Down(Me, "203.0.113.1", 1);

        var s = Assert.Single(m.Connections(App, 0, 1));
        Assert.Equal(first, s.First);
        Assert.Equal(clock.Seconds, s.Last);
        Assert.Equal(1 << 14 | 1 << 16, s.Hours); // local hours, and none for the hour without traffic
    }

    [Fact]
    public void Each_app_has_its_own_list()
    {
        var m = Monitor(clock);
        m.Name("203.0.113.1", "a.example");
        m.Down(Me, "203.0.113.1", 1000);
        m.Down(Other, "203.0.113.1", 5);

        Assert.Equal(1000, Find(m.Connections(App, 0, 1), "a.example").Down);
        Assert.Equal(5, Find(m.Connections(OtherApp, 0, 1), "a.example").Down);
        Assert.Empty(m.Connections(@"c:\nothing.exe", 0, 1));
    }

    [Fact]
    public void A_server_keeps_at_most_four_ports()
    {
        var m = Monitor(clock);
        for (var port = 5001; port <= 5007; port++) m.Down(Me, "198.51.100.20", 1, port);

        Assert.Equal([5001, 5002, 5003, 5004], Assert.Single(m.Connections(App, 0, 1)).Ports);
    }

    [Fact]
    public void Today_survives_a_restart_and_keeps_the_names()
    {
        var m = Monitor(clock);
        m.Name("203.0.113.2", "a.example");
        m.Down(Me, "203.0.113.2", 1050);
        m.Up(Me, "203.0.113.2", 200);
        m.Save();
        m.SaveConnections();
        Assert.Equal(["conns-2026-03-10.json"], Files("conns-*"));

        var again = Monitor(clock);
        Assert.Equal((1050, 200), (Find(again.Connections(App, 0, 1), "a.example").Down, Find(again.Connections(App, 0, 1), "a.example").Up));

        // Windows does not look the name up again, so the saved one has to do.
        again.Down(Me, "203.0.113.2", 10);
        Assert.Equal(1060, Assert.Single(again.Connections(App, 0, 1)).Down);
    }

    [Fact]
    public void Switching_on_after_loading_picks_the_day_up()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1050);
        m.Save();
        m.SaveConnections();

        var late = Monitor(clock, keepConnections: false);
        Assert.Empty(late.Connections(App, 0, 1));
        late.KeepConnections = true;
        Assert.Equal(1050, Assert.Single(late.Connections(App, 0, 1)).Down);
    }

    [Fact]
    public void An_app_with_very_many_addresses_keeps_its_largest_and_groups_the_rest()
    {
        var m = Monitor(clock);
        long sent = 0;
        for (var i = 1; i <= 1500; i++)
        {
            sent += i * 10;
            m.Down(Me, $"10.{i / 250}.{i % 250}.7", i * 10, port: 6881, udp: true);
        }

        var list = m.Connections(App, 0, 1);
        Assert.InRange(list.Count, 1, 600);
        Assert.Equal(sent, list.Sum(s => s.Down)); // nothing is lost from the total
        var rest = Find(list, "");
        Assert.True(rest.Down > 0);
        Assert.Equal(1 << 14, rest.Hours);
        Assert.Equal(clock.Seconds, rest.First);
        Assert.Equal(15000, Find(list, "10.6.0.7").Down); // the largest keeps its own entry
        Assert.DoesNotContain(list, s => s.Host == "10.0.1.7"); // the smallest does not
    }

    [Fact]
    public void Several_days_are_added_up()
    {
        SaveDay(1, App, new Seen("a.example", "203.0.113.9", [80], 100, 1, 1000, 2000, 1), new Seen("old.example", "192.0.2.1", [443], 9, 9, 1500, 1600, 2));
        SaveDay(3, App, new Seen("a.example", "203.0.113.8", [22], 30, 3, 500, 600, 4));
        SaveDay(10, App, new Seen("ancient.example", "192.0.2.2", [443], 1, 1, 100, 200, 8));
        var m = Monitor(clock);
        m.Name("203.0.113.2", "a.example");
        m.Down(Me, "203.0.113.2", 1050);
        m.Up(Me, "203.0.113.2", 200, udp: true);

        Assert.Equal(["a.example=100", "old.example=9"], m.Connections(App, 1, 1).OrderBy(s => s.Host).Select(s => $"{s.Host}={s.Down}"));

        var week = m.Connections(App, 0, 7);
        var a = Find(week, "a.example");
        Assert.Equal((1180, 204), (a.Down, a.Up));
        Assert.Equal((500, clock.Seconds), (a.First, a.Last)); // the oldest first, the newest last
        Assert.Equal(1 << 14 | 1 | 4, a.Hours);
        Assert.Equal([22, 80, 443, 443 + Udp], a.Ports.Order());
        Assert.Equal("203.0.113.2", a.Ip); // the newest address
        Assert.DoesNotContain(week, s => s.Host == "ancient.example");
        Assert.Equal(1, Find(m.Connections(App, 0, 30), "ancient.example").Down);
    }

    [Fact]
    public void A_period_can_end_before_today()
    {
        SaveDay(1, App, new Seen("one.example", "192.0.2.1", [443], 1, 0, 1, 2, 1));
        SaveDay(2, App, new Seen("two.example", "192.0.2.2", [443], 2, 0, 1, 2, 1));
        SaveDay(3, App, new Seen("three.example", "192.0.2.3", [443], 3, 0, 1, 2, 1));
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1);

        Assert.Equal(["one.example", "two.example"], m.Connections(App, 1, 2).Select(s => s.Host).Order());
    }

    [Fact]
    public void A_damaged_day_is_skipped_and_set_aside()
    {
        SaveDay(1, App, new Seen("a.example", "203.0.113.9", [80], 100, 1, 1000, 2000, 1));
        File.WriteAllText(DayFile(2), "{ this is not json");
        var m = Monitor(clock);

        Assert.Equal(100, Assert.Single(m.Connections(App, 0, 7)).Down);
        Assert.False(File.Exists(DayFile(2)));
        Assert.True(File.Exists(DayFile(2) + ".invalid"));
    }

    [Fact]
    public void A_file_edited_by_hand_is_filled_in_or_dropped()
    {
        var app = JsonSerializer.Serialize(App);
        File.WriteAllText(DayFile(1), $$"""{{{app}}:[{"Host":"bare.example","Down":4,"Up":0,"First":1,"Last":2,"Hours":1},{"Down":9},null],"c:\\x.exe":null}""");
        var m = Monitor(clock);

        var bare = Assert.Single(m.Connections(App, 1, 1));
        Assert.Equal(("bare.example", "", 4L), (bare.Host, bare.Ip, bare.Down));
        Assert.Empty(bare.Ports);
        Assert.Empty(m.Connections(@"c:\x.exe", 1, 1));
    }

    [Fact]
    public void Old_days_are_pruned_together_with_the_usage()
    {
        SaveDay(3, App, new Seen("a.example", "203.0.113.8", [22], 30, 3, 500, 600, 4));
        SaveDay(10, App, new Seen("ancient.example", "192.0.2.2", [443], 1, 1, 100, 200, 8));
        var m = Monitor(clock);

        m.Prune(5);

        Assert.Equal(["conns-2026-03-07.json"], Files("conns-*"));
    }

    [Fact]
    public void Clearing_deletes_the_files_and_the_memory_but_not_the_usage()
    {
        SaveDay(1, App, new Seen("a.example", "203.0.113.9", [80], 100, 1, 1000, 2000, 1));
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1000);
        m.Save();
        m.SaveConnections();

        m.KeepConnections = false;
        Assert.Empty(m.Connections(App, 0, 7)); // switched off: nothing is reported
        m.ClearConnections();
        Assert.Empty(Files("conns-*"));
        Assert.NotEmpty(Files("usage-*"));

        m.KeepConnections = true;
        Assert.Empty(m.Connections(App, 0, 1));

        // A connection that was open before goes on counting, from nothing.
        m.Down(Me, "203.0.113.1", 3);
        Assert.Equal(3, Assert.Single(m.Connections(App, 0, 1)).Down);
    }

    [Fact]
    public void Deleting_the_history_removes_both_kinds_of_files()
    {
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1000);
        m.Save();
        m.SaveConnections();
        Assert.NotEmpty(Files("usage-*"));
        Assert.NotEmpty(Files("conns-*"));

        m.ClearHistory();

        Assert.Empty(Files("usage-*"));
        Assert.Empty(Files("conns-*"));
        Assert.Empty(m.Connections(App, 0, 1));
    }
}
