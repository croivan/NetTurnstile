using System.Text;

namespace NetTurnstile.Tests;

/// <summary>The files in the data folder: one per day, settings, and the CSV export.</summary>
public class StorageTests : InFolder
{
    static readonly DateOnly Day = new(2026, 3, 10);

    sealed record Note(string Text);

    [Fact]
    public void A_day_without_a_file_or_without_a_folder_reads_as_nothing()
    {
        Assert.Null(new DayFiles<Note>(Dir, "note-").Read(Day));
        Assert.Null(new DayFiles<Note>(Path.Combine(Dir, "missing"), "note-").Read(Day));
        Assert.Empty(new DayFiles<Note>(Path.Combine(Dir, "missing"), "note-").Days());
    }

    [Fact]
    public void Writing_creates_the_folder_and_leaves_no_temporary_file()
    {
        var dir = Path.Combine(Dir, "new");
        var files = new DayFiles<Note>(dir, "note-");

        files.Write(Day, new Note("first"));
        files.Write(Day, new Note("second"));

        Assert.Equal(["note-2026-03-10.json"], Directory.GetFiles(dir).Select(Path.GetFileName));
        Assert.Equal(new Note("second"), files.Read(Day));
    }

    [Fact]
    public void A_file_that_cannot_be_understood_is_set_aside_not_deleted()
    {
        var file = Path.Combine(Dir, "note-2026-03-10.json");
        File.WriteAllText(file, "{ broken");
        var files = new DayFiles<Note>(Dir, "note-");

        Assert.Null(files.Read(Day));

        Assert.False(File.Exists(file));
        Assert.Equal("{ broken", File.ReadAllText(file + ".invalid"));
        Assert.Empty(files.Days());
    }

    [Fact]
    public void Days_are_listed_oldest_first_and_other_files_are_ignored()
    {
        var files = new DayFiles<Note>(Dir, "note-");
        foreach (var day in new[] { Day, Day.AddDays(-30), Day.AddDays(1) }) files.Write(day, new Note(""));
        File.WriteAllText(Path.Combine(Dir, "note-yesterday.json"), "{}");
        File.WriteAllText(Path.Combine(Dir, "note-2026-13-45.json"), "{}");
        File.WriteAllText(Path.Combine(Dir, "other-2026-03-10.json"), "{}");

        Assert.Equal([Day.AddDays(-30), Day, Day.AddDays(1)], files.Days());

        Assert.Equal(2, files.Delete(d => d <= Day));
        Assert.Equal([Day.AddDays(1)], files.Days());
        Assert.True(File.Exists(Path.Combine(Dir, "other-2026-03-10.json")));
        Assert.True(File.Exists(Path.Combine(Dir, "note-yesterday.json")));
    }

    [Fact]
    public void File_names_do_not_depend_on_the_language_of_Windows()
    {
        var before = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA"); // another calendar
            var files = new DayFiles<Note>(Dir, "note-");
            files.Write(Day, new Note(""));
            Assert.Equal(["note-2026-03-10.json"], Files("note-*"));
            Assert.Equal([Day], files.Days());
        }
        finally { Thread.CurrentThread.CurrentCulture = before; }
    }

    [Fact]
    public void A_day_that_has_ended_is_read_once()
    {
        var store = new UsageStore(Dir);
        store.Write(Day, new() { ["a"] = new Usage("A", "", 1, 0) });
        Assert.Equal(1, store.Read(Day, true)["a"].Down);

        // Somebody else changes the file: an ended day is not read again, the running day is.
        new UsageStore(Dir).Write(Day, new() { ["a"] = new Usage("A", "", 2, 0) });
        Assert.Equal(1, store.Read(Day, true)["a"].Down);
        Assert.Equal(2, store.Read(Day, false)["a"].Down);

        store.Write(Day, new() { ["a"] = new Usage("A", "", 3, 0) }); // its own writing is noticed
        Assert.Equal(3, store.Read(Day, true)["a"].Down);

        Assert.Equal(1, store.Delete(_ => true));
        Assert.Empty(store.Read(Day, true));
        Assert.Empty(store.Read(Day.AddDays(1), true)); // a day that was never written
    }

    [Fact]
    public void The_export_has_a_row_per_app_per_day_largest_first()
    {
        var file = Path.Combine(Dir, "out.csv");
        var days = new (DateOnly, IReadOnlyDictionary<string, Usage>)[]
        {
            (Day.AddDays(-1), new Dictionary<string, Usage> { ["a"] = new("Small", @"C:\small.exe", 1, 2), ["b"] = new("Big", @"C:\big.exe", 3000000000, 4) }),
            (Day, new Dictionary<string, Usage> { ["a"] = new("Small", @"C:\small.exe", 5, 6) }),
        };

        Assert.Equal(3, UsageStore.WriteCsv(file, days));

        Assert.Equal(
        [
            "Date,App,Path,Download (bytes),Upload (bytes),Total (bytes)",
            @"2026-03-09,Big,C:\big.exe,3000000000,4,3000000004",
            @"2026-03-09,Small,C:\small.exe,1,2,3",
            @"2026-03-10,Small,C:\small.exe,5,6,11",
        ], File.ReadAllLines(file));
        Assert.Equal(Encoding.UTF8.GetPreamble(), File.ReadAllBytes(file)[..3]); // the mark Excel needs for names
    }

    [Theory]
    [InlineData("Plain", "Plain")]
    [InlineData("Čačkalica ž", "Čačkalica ž")]
    [InlineData("Comma, Inc.", "\"Comma, Inc.\"")]
    [InlineData("Say \"hi\"", "\"Say \"\"hi\"\"\"")]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")] // a spreadsheet would run it as a formula
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("=1,2", "\"'=1,2\"")]
    public void Names_in_the_export_cannot_break_or_run_in_a_spreadsheet(string name, string cell)
    {
        var file = Path.Combine(Dir, "out.csv");

        UsageStore.WriteCsv(file, [(Day, new Dictionary<string, Usage> { ["a"] = new(name, "", 1, 2) })]);

        Assert.Equal($"2026-03-10,{cell},,1,2,3", File.ReadAllLines(file)[1]);
    }

    [Fact]
    public void Settings_start_with_the_defaults_when_there_is_no_file_or_a_damaged_one()
    {
        Assert.Equal(new AppSettings(), AppSettings.Load(Dir), Same);
        Assert.Equal(new AppSettings(), AppSettings.Load(Path.Combine(Dir, "missing")), Same);

        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{ broken");
        Assert.Equal(new AppSettings(), AppSettings.Load(Dir), Same);

        var defaults = new AppSettings();
        Assert.True(defaults.KeepConnections && defaults.CheckUpdates && defaults.NotifyNew);
        Assert.Equal(90, defaults.KeepDays);
    }

    [Fact]
    public void Settings_are_saved_and_read_back()
    {
        var dir = Path.Combine(Dir, "new");
        var settings = new AppSettings { Theme = "dark", KeepDays = 0, MonthlyLimitGb = 12.5, KeepConnections = false, UpdateChecked = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc), Window = [1, 2, 3, 4, 1] };

        settings.Save(dir);

        Assert.Equal(settings, AppSettings.Load(dir), Same);
    }

    [Fact]
    public void Settings_from_an_older_or_newer_version_still_load()
    {
        File.WriteAllText(Path.Combine(Dir, "settings.json"), """{"Theme":"light","Bits":true,"SomethingFromTheFuture":[1,2]}""");

        var settings = AppSettings.Load(Dir);

        Assert.Equal(new AppSettings { Theme = "light", Bits = true }, settings, Same); // what the file lacks keeps its default
    }

    /// <summary>Records compare an array by reference; the window position is compared by value here.</summary>
    static bool Same(AppSettings a, AppSettings b) =>
        a with { Window = null } == b with { Window = null } && (a.Window ?? []).SequenceEqual(b.Window ?? []);
}
