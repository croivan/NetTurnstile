using System.Net;
using System.Text.Json;

namespace NetTurnstile.Tests;

/// <summary>Stands in for the window: keeps what the page would have been sent.</summary>
sealed class FakeShell : IShell
{
    readonly List<JsonElement> sent = [];

    public string Platform { get; init; } = "windows";
    public bool Showing { get; set; } = true;
    public bool StartsAtLogin { get; private set; }
    public bool LoginFails { get; init; }
    public string? CsvFile { get; init; }
    public List<string> Asked { get; } = [];

    public void Send(string json) { lock (sent) sent.Add(JsonDocument.Parse(json).RootElement); }
    public void Post(Action work) => work();
    public void Notify(string title, string text, bool warning) => Asked.Add($"notify {title}: {text}");
    public void ShowSpeed(string down, string up) { }
    public void ApplyTheme(string theme) => Asked.Add("theme " + theme);
    public void Copy(string text) => Asked.Add("copy " + text);
    public void OpenPage(string address) => Asked.Add("page " + address);
    public void OpenFolder(string folder) => Asked.Add("folder " + folder);
    public void Reveal(string path) => Asked.Add("reveal " + path);
    public AppInfo? PickProgram() { Asked.Add("program"); return null; }
    public string? PickCsvFile(string suggestedName) => CsvFile;

    public void SetStartAtLogin(bool on)
    {
        if (LoginFails) throw new InvalidOperationException("not from here");
        StartsAtLogin = on;
    }

    /// <summary>The messages of one type, oldest first.</summary>
    public JsonElement[] Of(string type) { lock (sent) return [.. sent.Where(m => m.GetProperty("type").GetString() == type)]; }
    public JsonElement Last(string type) => Of(type)[^1];
}

/// <summary>What the page asks for and gets, without a window.</summary>
public class SessionTests : InFolder
{
    Session Session(FakeShell shell, IBlocker? blocker = null) => new(shell, Apps, blocker, Dir, Path.Combine(Dir, "none"), new Version(1, 2, 3));

    static string Command(string cmd, object? value = null) => JsonSerializer.Serialize(new { cmd, value });

    /// <summary>One app that received 1000 bytes from an address on the internet and 50 from no address in particular.</summary>
    static void SomeTraffic(Session session)
    {
        session.Monitor.Down(100, "203.0.113.1", 1000);
        session.Monitor.Down(100, "0.0.0.0", 50, port: 0, udp: true);
        session.Monitor.Tick();
    }

    [Theory]
    [InlineData("mac")]
    [InlineData("windows")]
    public async Task A_page_that_is_ready_gets_settings_data_and_rules(string platform)
    {
        var shell = new FakeShell { Platform = platform };
        var session = Session(shell);
        SomeTraffic(session);
        Assert.False(session.Ready);
        await session.HandleAsync(Command("ready"));

        Assert.True(session.Ready);
        var settings = shell.Last("settings");
        Assert.Equal((platform, false, "1.2.3"), (settings.GetProperty("platform").GetString(), settings.GetProperty("canBlock").GetBoolean(), settings.GetProperty("version").GetString()));
        Assert.Equal(1050, shell.Last("data").GetProperty("apps")[0].GetProperty("todayDown").GetInt64());
        Assert.Equal(0, shell.Last("rules").GetProperty("rules").GetArrayLength());
        Assert.Empty(shell.Of("error"));
    }

    [Theory]
    [InlineData("""{"cmd":"blockIp","value":{"address":"203.0.113.1","minutes":0}}""")]
    [InlineData("""{"cmd":"unblock","value":"1"}""")]
    [InlineData("""{"cmd":"unblockAll"}""")]
    [InlineData("""{"cmd":"blockFile"}""")]
    public async Task Without_a_blocker_every_block_is_refused_with_a_message(string command)
    {
        var shell = new FakeShell();
        var session = Session(shell);
        await session.HandleAsync(Command("ready"));
        await session.HandleAsync(command);
        Assert.Equal("Blocking isn’t available on this system yet.", shell.Last("error").GetProperty("text").GetString());
        Assert.DoesNotContain("program", shell.Asked); // no file dialog for something that cannot work
    }

    [Fact]
    public async Task An_address_that_stands_for_none_has_no_country()
    {
        await File.WriteAllBytesAsync(Path.Combine(Dir, CountryData.FileName), Packed("# 2026-01-01\n203.0.113.0,203.0.113.255,HR\n"));
        var shell = new FakeShell();
        var session = Session(shell);
        session.Load();
        for (var i = 0; i < 100 && shell.Of("settings").LastOrDefault() is var s && (s.ValueKind == JsonValueKind.Undefined || s.GetProperty("countryData").GetString() == null); i++)
        {
            await Task.Delay(50);
            await session.HandleAsync(Command("ready"));
        }
        SomeTraffic(session);
        await session.HandleAsync(Command("connHistory", new { id = FakeApps.IdOf(100), period = "today" }));
        var list = shell.Last("connHistory").GetProperty("list").EnumerateArray().ToDictionary(c => c.GetProperty("ip").GetString()!, c => c.GetProperty("country").GetString());
        Assert.Equal("HR", list["203.0.113.1"]);
        Assert.Null(list["0.0.0.0"]);

        await session.HandleAsync(Command("view", "countries"));
        Assert.Equal(["HR", ""], shell.Last("data").GetProperty("countries").EnumerateArray().Select(c => c.GetProperty("code").GetString())); // "" is the group without a country
    }

    static byte[] Packed(string text)
    {
        using var stream = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionLevel.Optimal)) gzip.Write(System.Text.Encoding.ASCII.GetBytes(text));
        return stream.ToArray();
    }

    [Fact]
    public async Task A_changed_setting_is_saved_and_sent_back()
    {
        var shell = new FakeShell();
        var session = Session(shell);
        await session.HandleAsync(Command("set", new { key = "theme", to = "dark" }));
        await session.HandleAsync(Command("set", new { key = "keepDays", to = 30 }));
        Assert.Equal(["theme dark"], shell.Asked);
        Assert.Equal(("dark", 30), (shell.Last("settings").GetProperty("theme").GetString(), shell.Last("settings").GetProperty("keepDays").GetInt32()));
        Assert.Equal(("dark", 30), (Session(new FakeShell()).Settings.Theme, AppSettings.Load(Dir).KeepDays));
    }

    [Fact]
    public async Task A_switch_that_could_not_be_changed_goes_back()
    {
        var shell = new FakeShell { LoginFails = true };
        var session = Session(shell);
        await session.HandleAsync(Command("ready"));
        await session.HandleAsync(Command("set", new { key = "autostart", to = true }));
        Assert.Equal("not from here", shell.Last("error").GetProperty("text").GetString());
        Assert.Equal(2, shell.Of("settings").Length);
        Assert.False(shell.Last("settings").GetProperty("autostart").GetBoolean());
    }

    [Fact]
    public async Task No_traffic_data_is_sent_while_nobody_can_see_the_page()
    {
        var shell = new FakeShell();
        var session = Session(shell);
        await session.HandleAsync(Command("ready"));
        var before = shell.Of("data").Length;
        shell.Showing = false;
        session.Tick();
        Assert.Equal(before, shell.Of("data").Length);
        shell.Showing = true;
        session.Tick();
        Assert.True(shell.Last("data").GetProperty("full").GetBoolean()); // the graph is sent whole, because the page missed a part of it
    }

    [Fact]
    public async Task Exporting_can_be_cancelled()
    {
        var shell = new FakeShell();
        await Session(shell).HandleAsync(Command("exportCsv"));
        Assert.Empty(shell.Of("note"));

        var file = Path.Combine(Dir, "out.csv");
        shell = new FakeShell { CsvFile = file };
        var session = Session(shell);
        SomeTraffic(session);
        await session.HandleAsync(Command("exportCsv"));
        Assert.Equal("Exported 1 rows to out.csv", shell.Last("note").GetProperty("text").GetString());
        Assert.Equal(2, File.ReadAllLines(file).Length);
    }
}
