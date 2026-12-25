namespace NetTurnstile.Tests;

/// <summary>What happens at midnight, local time, while the app keeps running.</summary>
public class DayChangeTests : InFolder
{
    const int Me = 100;
    static readonly string App = FakeApps.IdOf(Me);

    [Fact]
    public void At_midnight_the_day_is_saved_and_a_new_one_starts()
    {
        var clock = TestClock.At(2026, 3, 10, 23, 59);
        var m = Monitor(clock);
        m.Name("203.0.113.1", "a.example");
        m.Down(Me, "203.0.113.1", 1000);

        m.Run(clock, TimeSpan.FromSeconds(90)); // 00:00:30 the next day

        Assert.Equal(["usage-2026-03-10.json"], Files("usage-*"));
        Assert.Equal(["conns-2026-03-10.json"], Files("conns-*"));
        Assert.Equal(1000, new UsageStore(Dir).Read(new DateOnly(2026, 3, 10), true)[App].Down);

        Assert.Empty(m.Connections(App, 0, 1));
        Assert.Equal(1000, Assert.Single(m.Connections(App, 1, 1)).Down);
        var days = m.History(2).Days;
        Assert.Equal([new DayTotal(new DateOnly(2026, 3, 10), 1000, 0), new DayTotal(new DateOnly(2026, 3, 11), 0, 0)], days);
    }

    [Fact]
    public void A_connection_open_over_midnight_counts_towards_the_new_day()
    {
        var clock = TestClock.At(2026, 3, 10, 23, 59);
        var m = Monitor(clock);
        m.Name("203.0.113.1", "a.example");
        m.Down(Me, "203.0.113.1", 1000);
        m.Run(clock, TimeSpan.FromSeconds(90));

        m.Down(Me, "203.0.113.1", 50);

        var today = Assert.Single(m.Connections(App, 0, 1));
        Assert.Equal(("a.example", 50L, clock.Seconds, 1), (today.Host, today.Down, today.First, today.Hours));
        Assert.Equal(1000, Assert.Single(m.Connections(App, 1, 1)).Down); // yesterday is not touched
        Assert.Equal(1050, Assert.Single(m.Connections(App, 0, 2)).Down);

        m.Save();
        Assert.Equal(50, new UsageStore(Dir).Read(new DateOnly(2026, 3, 11), false)[App].Down);
    }

    [Fact]
    public void The_day_is_the_local_one_not_the_one_in_UTC()
    {
        var clock = TestClock.At(2026, 3, 11, 0, 30); // still 22:30 on the 10th in UTC
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1);
        m.Save();
        m.SaveConnections();

        Assert.Equal(["usage-2026-03-11.json"], Files("usage-*"));
        Assert.Equal(["conns-2026-03-11.json"], Files("conns-*"));
        Assert.Equal(1, Assert.Single(m.Connections(App, 0, 1)).Hours); // the hour after midnight
    }

    [Fact]
    public void A_new_month_starts_its_total_from_zero()
    {
        var clock = TestClock.At(2026, 3, 31, 23, 59);
        var m = Monitor(clock);
        m.Down(Me, "203.0.113.1", 1000);
        m.Up(Me, "203.0.113.1", 10);
        Assert.Equal((1000, 10), m.MonthTotal());

        m.Run(clock, TimeSpan.FromSeconds(90));

        Assert.Equal((0, 0), m.MonthTotal());
        m.Down(Me, "203.0.113.1", 7);
        Assert.Equal((7, 0), m.MonthTotal());
    }

    [Fact]
    public void The_month_total_includes_the_saved_days_of_this_month_only()
    {
        var store = new UsageStore(Dir);
        store.Write(new DateOnly(2026, 2, 28), new() { [App] = new Usage("App", @"C:\a.exe", 5000, 0) });
        store.Write(new DateOnly(2026, 3, 1), new() { [App] = new Usage("App", @"C:\a.exe", 100, 10) });
        store.Write(new DateOnly(2026, 3, 9), new() { [App] = new Usage("App", @"C:\a.exe", 200, 20) });
        var m = Monitor(TestClock.At(2026, 3, 10, 12));
        m.Down(Me, "203.0.113.1", 1);

        Assert.Equal((301, 30), m.MonthTotal());
    }
}
