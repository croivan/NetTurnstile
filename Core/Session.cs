using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace NetTurnstile.Core;

/// <summary>What the shared part of the app needs from the window it runs in. Everything is called on the window's own thread.</summary>
public interface IShell
{
    /// <summary>"windows" or "mac". The page words a few things differently.</summary>
    string Platform { get; }

    /// <summary>Whether somebody can see the page right now. While nobody can, it gets no traffic data.</summary>
    bool Showing { get; }

    /// <summary>Hands a message, already written as JSON, to the page.</summary>
    void Send(string json);

    /// <summary>Runs something on the window's thread later. Safe to call from any thread.</summary>
    void Post(Action work);
    void Notify(string title, string text, bool warning = false);

    /// <summary>The speeds to show on the icon next to the clock or in the menu bar.</summary>
    void ShowSpeed(string down, string up);

    /// <summary>Applies "light", "dark" or "system" to what the page does not draw itself.</summary>
    void ApplyTheme(string theme);
    void Copy(string text);
    void OpenPage(string address);
    void OpenFolder(string folder);

    /// <summary>Shows a program in the file manager.</summary>
    void Reveal(string path);

    /// <summary>Asks for a program to block. Null when the user cancels.</summary>
    AppInfo? PickProgram();

    /// <summary>Asks where to save a CSV file. Null when the user cancels.</summary>
    string? PickCsvFile(string suggestedName);

    /// <summary>Starting with the computer. Both may take a moment and are called off the window's thread.</summary>
    bool StartsAtLogin { get; }
    void SetStartAtLogin(bool on);
}

/// <summary>
/// The app without its window: keeps the settings, answers the page's commands and does the work that is due every second.
/// Windows and macOS put their own window around it. Without a blocker the app only monitors.
/// </summary>
public sealed class Session
{
    static readonly int[] BlockMinutes = [0, 60, 240, 480, 1440, 10080];
    const int ServersShown = 1000;

    readonly IShell shell;
    readonly IAppResolver resolver;
    readonly IBlocker? blocker;
    readonly string dataDir, shippedCountries;
    readonly Version current;
    readonly HashSet<string> iconsSent = [];
    readonly ConcurrentQueue<string> newApps = new();
    volatile CountryData? countries;
    string? expanded;
    bool ready, sendFull = true, byCountry, endingBlocks, updatingCountries, checkingUpdate;
    int ticks;

    /// <param name="shippedCountries">The country list that came with the app. A newer one in the data folder wins.</param>
    public Session(IShell shell, IAppResolver resolver, IBlocker? blocker, string dataDir, string shippedCountries, Version current)
    {
        (this.shell, this.resolver, this.blocker, this.dataDir, this.shippedCountries, this.current) = (shell, resolver, blocker, dataDir, shippedCountries, current);
        Settings = AppSettings.Load(dataDir);
        Monitor = new TrafficMonitor(resolver, new UsageStore(dataDir), dataDir, TimeProvider.System) { Locate = Locate, KeepConnections = Settings.KeepConnections };
    }

    public AppSettings Settings { get; private set; }
    public TrafficMonitor Monitor { get; }

    /// <summary>True once the page has loaded and can show messages.</summary>
    public bool Ready => ready;

    /// <summary>0.0.0.0 stands for a socket without one fixed address on the other side, so it is nowhere in particular.</summary>
    string? Locate(IPAddress ip) => ip.Equals(IPAddress.Any) ? null : countries?.Find(ip);

    string CountryFile => Path.Combine(dataDir, CountryData.FileName);

    public void Load()
    {
        Monitor.Load();
        Monitor.Prune(Settings.KeepDays);
        Monitor.NewApp += newApps.Enqueue;
        _ = Task.Run(LoadCountries);
    }

    public void Connect(ITrafficSource source)
    {
        source.Traffic += Monitor.OnTraffic;
        source.NameResolved += Monitor.OnName;
        source.ProcessExited += Monitor.OnExit;
        source.Failed += m => shell.Post(() => Error("Traffic monitoring stopped: " + m));
    }

    public void Save()
    {
        Monitor.Save();
        Monitor.SaveConnections();
    }

    /// <summary>Remembers left, top, width, height and whether the window was maximized.</summary>
    public void RememberWindow(int[] place)
    {
        Settings = Settings with { Window = place };
        Settings.Save(dataDir);
    }

    /// <summary>Reading the list takes a moment, so the window does not wait for it.</summary>
    void LoadCountries()
    {
        countries = CountryData.Load(CountryFile, shippedCountries);
        shell.Post(async () => { if (ready) await Guard(SendSettings); });
    }

    /// <summary>Call once a second.</summary>
    public void Tick()
    {
        Monitor.Tick();
        ticks++;
        if (ticks % 5 == 0) _ = EndTimedBlocks();
        if (ticks % 600 == 20 && Settings.CheckUpdates && UpdateCheckDue) _ = CheckForUpdateQuietly();
        if (ticks % 30 == 0) { Monitor.Save(); WarnAboutLimit(); }
        if (ticks % 300 == 0) Monitor.SaveConnections();
        if (ticks % 10 == 0) Announce();
        if (ticks % 3600 == 0) Monitor.Prune(Settings.KeepDays);
        var (down, up) = Monitor.Speed;
        shell.ShowSpeed(Format.Rate(down, Settings.Bits), Format.Rate(up, Settings.Bits));
        if (ready && shell.Showing) SendData(); else sendFull = true;
    }

    /// <summary>Groups new apps into one notification instead of a burst.</summary>
    void Announce()
    {
        var names = new List<string>();
        while (newApps.TryDequeue(out var n)) names.Add(n);
        if (names.Count == 0 || !Settings.NotifyNew) return;
        var text = string.Join(", ", names.Take(4)) + (names.Count > 4 ? $" and {names.Count - 4} more" : "");
        shell.Notify(names.Count == 1 ? "New app on the network" : "New apps on the network", text);
    }

    /// <summary>Warns once at 80% and once at 100% of the monthly limit.</summary>
    void WarnAboutLimit()
    {
        if (Settings.MonthlyLimitGb <= 0) return;
        var (down, up) = Monitor.MonthTotal();
        double used = down + up, limit = Settings.MonthlyLimitGb * 1e9;
        var level = used >= limit ? 100 : used >= limit * 0.8 ? 80 : 0;
        var month = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (level == 0 || Settings.LimitAlert == $"{month}:{level}" || Settings.LimitAlert == $"{month}:100") return;
        Settings = Settings with { LimitAlert = $"{month}:{level}" };
        Settings.Save(dataDir);
        shell.Notify(level == 100 ? "Monthly data limit reached" : "Close to your monthly data limit",
            $"{Format.Size(used)} of {Format.Size(limit)} used this month.", warning: true);
    }

    async Task EndTimedBlocks()
    {
        if (blocker == null || endingBlocks) return;
        endingBlocks = true;
        try
        {
            var ended = await Task.Run(() => blocker.RemoveExpired(DateTimeOffset.UtcNow));
            if (ended.Count == 0) return;
            var names = string.Join(", ", ended.Select(r => r.Name));
            await SendRules($"Block ended: {names}");
            shell.Notify(ended.Count == 1 ? "Block ended" : "Blocks ended", $"No longer blocked: {names}");
        }
        catch (Exception ex) { Error("A timed block could not be removed: " + ex.Message); } // runs on a timer with nobody waiting for it; the next round tries again
        finally { endingBlocks = false; }
    }

    /// <summary>The newer version GitHub reported, if there is one.</summary>
    string? NewVersion => Version.TryParse(Settings.UpdateSeen, out var seen) && seen > current ? seen.ToString() : null;

    /// <summary>Once a day. A check dated in the future means the clock was changed, so that one does not count.</summary>
    bool UpdateCheckDue => Settings.UpdateChecked is not { } last || last < DateTime.UtcNow.AddDays(-1) || last > DateTime.UtcNow;

    /// <summary>asked is true when the user pressed the button and waits for an answer.</summary>
    async Task CheckForUpdate(bool asked)
    {
        if (checkingUpdate) return;
        checkingUpdate = true;
        try
        {
            Version? latest;
            try { latest = await UpdateCheck.LatestAsync(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
            {
                if (asked) throw new InvalidOperationException("Couldn’t check for a new version. Try again later.", ex);
                return; // being offline is normal; the next round tries again
            }
            Settings = Settings with { UpdateChecked = DateTime.UtcNow, UpdateSeen = latest?.ToString() ?? "" };
            if (NewVersion is { } found && Settings.UpdateNotified != found)
            {
                Settings = Settings with { UpdateNotified = found };
                shell.Notify("A new version is available", $"NetTurnstile {found} is ready to download. Open NetTurnstile to get it.");
            }
            Settings.Save(dataDir);
            if (asked) Note(NewVersion is { } version ? $"Version {version} is available" : "You have the latest version");
        }
        finally
        {
            checkingUpdate = false;
            if (ready) await SendSettings();
        }
    }

    async Task CheckForUpdateQuietly()
    {
        try { await CheckForUpdate(false); }
        catch (Exception ex) { Error("Checking for a new version failed: " + ex.Message); } // runs on a timer with nobody waiting for it
    }

    void SendData()
    {
        Send(Monitor.Snapshot(expanded, iconsSent, sendFull, byCountry));
        sendFull = false;
    }

    /// <summary>"Blocked: name", with the end time for a block that ends by itself.</summary>
    static string Blocked(string name, DateTimeOffset? until)
    {
        if (until is not { } end) return $"Blocked: {name}";
        var local = end.LocalDateTime;
        return $"Blocked until {local.ToString(local.Date == DateTime.Today ? "HH:mm" : "ddd d MMM, HH:mm", CultureInfo.InvariantCulture)}: {name}";
    }

    static string CountryName(string code)
    {
        try { return new RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code; }
    }

    IBlocker Blocker => blocker ?? throw new InvalidOperationException("Blocking isn’t available on this system yet.");

    /// <summary>Answers one command from the page. A failure is shown to the user.</summary>
    public Task HandleAsync(string json) => Guard(() => Answer(json));

    async Task Answer(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var value = root.TryGetProperty("value", out var given) ? given : default;
        string Arg() => value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        string Field(string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
        DateTimeOffset? Until()
        {
            var minutes = value.GetProperty("minutes").GetInt32();
            if (!BlockMinutes.Contains(minutes)) throw new InvalidOperationException("Unknown duration.");
            return minutes == 0 ? null : DateTimeOffset.UtcNow.AddMinutes(minutes);
        }
        switch (root.GetProperty("cmd").GetString())
        {
            case "ready": ready = sendFull = true; iconsSent.Clear(); await SendSettings(); SendData(); await SendRules(); break;
            case "expand": expanded = value.ValueKind == JsonValueKind.String ? value.GetString() : null; SendData(); break;
            case "view": byCountry = Arg() == "countries"; SendData(); break;
            case "blockApp":
                var app = Monitor.Find(Field("id")) ?? throw new InvalidOperationException("App not found.");
                var appUntil = Until();
                await Task.Run(() => Blocker.BlockApp(app.Path, app.Name, appUntil));
                await SendRules(Blocked(app.Name, appUntil)); break;
            case "blockFile":
                _ = Blocker;
                if (shell.PickProgram() is not { } picked) break;
                await Task.Run(() => Blocker.BlockApp(picked.Path, picked.Name, null));
                await SendRules(Blocked(picked.Name, null)); break;
            case "blockIp":
                var ip = Field("address"); var ipUntil = Until();
                await Task.Run(() => Blocker.BlockAddress(ip, ipUntil));
                await SendRules(Blocked(ip.Trim(), ipUntil)); break;
            case "blockCountry":
                var code = Field("code").ToUpperInvariant(); var landUntil = Until();
                var data = countries ?? throw new InvalidOperationException("Country data isn’t installed. Download it in Settings.");
                var land = CountryName(code);
                var kept = await Task.Run(() => Blocker.BlockCountry(code, land, data.RangesOf(code), landUntil));
                await SendRules(Blocked(land, landUntil) + (kept == 0 ? "" : kept == 1 ? ". One address this PC needs stays reachable." : $". {kept} addresses this PC needs stay reachable."));
                break;
            case "updateCountries": await UpdateCountries(); break;
            case "checkUpdate": await CheckForUpdate(true); break;
            case "openUpdate": shell.OpenPage(UpdateCheck.ReleasesPage); break;
            case "unblock": var id = Arg(); await Task.Run(() => Blocker.Unblock(id)); await SendRules("Unblocked"); break;
            case "unblockAll":
                var removed = 0;
                try { await Task.Run(() => { foreach (var r in Blocker.List()) { Blocker.Unblock(r.Id); removed++; } }); }
                finally { await SendRules(removed > 0 ? $"Removed {removed} blocks" : null); }
                break;
            case "set":
                try { await Change(value.GetProperty("key").GetString()!, value.GetProperty("to")); }
                finally { await SendSettings(); } // puts a switch back if the change failed
                break;
            case "history": SendHistory(value.GetInt32()); break;
            case "connHistory": await SendConnections(Field("id"), Field("period")); break;
            case "copy": var text = Arg(); if (text.Length is > 0 and <= 4096) { shell.Copy(text); Note("Copied"); } break;
            case "reveal":
                var where = Monitor.Find(Arg())?.Path;
                if (!Path.Exists(where)) throw new InvalidOperationException("The program is no longer at that location.");
                shell.Reveal(where); break;
            case "openData": shell.OpenFolder(dataDir); break;
            case "exportCsv":
                if (shell.PickCsvFile($"NetTurnstile usage {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv") is not { } file) break;
                Note($"Exported {Monitor.ExportCsv(file)} rows to {Path.GetFileName(file)}"); break;
            case "clearHistory": Monitor.ClearHistory(); Monitor.Save(); SendData(); Note("History deleted"); break;
            case "resetSettings":
                Settings = new AppSettings { Window = Settings.Window, UpdateChecked = Settings.UpdateChecked, UpdateSeen = Settings.UpdateSeen, UpdateNotified = Settings.UpdateNotified };
                Monitor.KeepConnections = Settings.KeepConnections;
                Settings.Save(dataDir); shell.ApplyTheme(Settings.Theme); await SendSettings(); Note("Default settings restored"); break;
        }
    }

    /// <summary>Downloads a fresh country list and rebuilds the country blocks from it, since their addresses may have changed.</summary>
    async Task UpdateCountries()
    {
        if (updatingCountries) return;
        updatingCountries = true;
        try
        {
            CountryData fresh;
            try { fresh = await Task.Run(() => CountryData.DownloadAsync(CountryFile)); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                throw new InvalidOperationException("The country list could not be downloaded. Check your connection and try again.", ex);
            }
            countries = fresh;
            var renewed = await Task.Run(() =>
            {
                var count = 0;
                foreach (var rule in Rules().Where(r => r.Kind == "country"))
                {
                    Blocker.Unblock(rule.Id);
                    Blocker.BlockCountry(rule.Value, rule.Name, fresh.RangesOf(rule.Value), rule.Until);
                    count++;
                }
                return count;
            });
            Note("Country list updated" + (renewed > 0 ? $", {renewed} country {(renewed == 1 ? "block" : "blocks")} renewed" : ""));
        }
        finally
        {
            updatingCountries = false;
            await SendSettings();
            await SendRules();
            SendData();
        }
    }

    async Task Change(string key, JsonElement to)
    {
        if (key == "autostart") { var on = to.GetBoolean(); await Task.Run(() => shell.SetStartAtLogin(on)); return; }
        if (key == "keepConnections")
        {
            // Switching it off also removes what was saved; a list of visited servers shouldn't outlive the choice not to keep one.
            var keep = Monitor.KeepConnections = to.GetBoolean();
            if (!keep) await Task.Run(Monitor.ClearConnections);
            Settings = Settings with { KeepConnections = keep };
            Settings.Save(dataDir);
            if (!keep) Note("Connection history turned off and deleted");
            return;
        }
        Settings = key switch
        {
            "theme" when to.GetString() is "system" or "light" or "dark" => Settings with { Theme = to.GetString()! },
            "closeToTray" => Settings with { CloseToTray = to.GetBoolean() },
            "notifyNew" => Settings with { NotifyNew = to.GetBoolean() },
            "bits" => Settings with { Bits = to.GetBoolean() },
            "compact" => Settings with { Compact = to.GetBoolean() },
            "checkUpdates" => Settings with { CheckUpdates = to.GetBoolean() },
            "sort" when to.GetProperty("key").GetString() is "name" or "down" or "up" or "today" or "conns" =>
                Settings with { SortKey = to.GetProperty("key").GetString()!, SortDesc = to.GetProperty("desc").GetBoolean() },
            "chartRange" when to.GetInt32() is 60 or 300 or 900 or 3600 => Settings with { ChartRange = to.GetInt32() },
            "monthlyLimitGb" when to.GetDouble() is >= 0 and <= 100000 => Settings with { MonthlyLimitGb = Math.Round(to.GetDouble(), 1), LimitAlert = "" },
            "keepDays" when to.GetInt32() is 0 or 30 or 90 or 365 => Settings with { KeepDays = to.GetInt32() },
            _ => throw new InvalidOperationException("Unknown setting."),
        };
        Settings.Save(dataDir);
        if (key == "theme") shell.ApplyTheme(Settings.Theme);
        if (key == "keepDays") Monitor.Prune(Settings.KeepDays);
    }

    async Task SendSettings()
    {
        var autostart = await Task.Run(() => shell.StartsAtLogin);
        Send(new
        {
            type = "settings", theme = Settings.Theme, closeToTray = Settings.CloseToTray, notifyNew = Settings.NotifyNew, bits = Settings.Bits,
            compact = Settings.Compact, sortKey = Settings.SortKey, sortDesc = Settings.SortDesc, chartRange = Settings.ChartRange,
            monthlyLimitGb = Settings.MonthlyLimitGb, keepDays = Settings.KeepDays, keepConnections = Settings.KeepConnections, autostart, dataDir,
            countryData = countries?.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            checkUpdates = Settings.CheckUpdates, update = NewVersion, updateChecked = Settings.UpdateChecked?.ToString("o"),
            version = current.ToString(), platform = shell.Platform, canBlock = blocker != null,
        });
    }

    IReadOnlyList<BlockRule> Rules() => blocker?.List() ?? [];

    async Task SendRules(string? note = null)
    {
        var rules = await Task.Run(Rules);
        Send(new { type = "rules", rules = rules.Select(r => new { id = r.Id, kind = r.Kind, name = r.Name, value = r.Value, until = r.Until?.ToUnixTimeSeconds() }), note });
    }

    void SendHistory(int days)
    {
        days = days is 30 or 90 ? days : 7;
        var report = Monitor.History(days);
        var (monthDown, monthUp) = Monitor.MonthTotal();
        Send(new
        {
            type = "history", days,
            list = report.Days.Select(d => new { date = d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), down = d.Down, up = d.Up }),
            apps = report.Apps.OrderByDescending(a => a.Value.Down + a.Value.Up).Take(100).Select(a => new
            {
                id = a.Key, name = a.Value.Name, path = a.Value.Path, down = a.Value.Down, up = a.Value.Up,
                icon = iconsSent.Contains(a.Key) ? null : IconOnce(a.Key, a.Value),
            }),
            month = new { down = monthDown, up = monthUp, limit = Settings.MonthlyLimitGb * 1e9 },
        });
    }

    /// <summary>The servers one app talked to. The period is "today", "yesterday", "7" or "30" days.</summary>
    async Task SendConnections(string id, string period)
    {
        var (skip, days) = period switch { "yesterday" => (1, 1), "7" => (0, 7), "30" => (0, 30), _ => (0, 1) };
        var seen = await Task.Run(() => Monitor.Connections(id, skip, days));
        Send(new
        {
            type = "connHistory", id, period, count = seen.Count,
            list = seen.OrderByDescending(s => s.Down + s.Up).Take(ServersShown).Select(s => new
            {
                host = s.Host, ip = s.Ip, ports = s.Ports, down = s.Down, up = s.Up, first = s.First, last = s.Last, hours = s.Hours,
                country = IPAddress.TryParse(s.Ip, out var ip) ? Locate(ip) : null,
            }),
        });
    }

    string? IconOnce(string id, Usage usage)
    {
        var icon = resolver.FromSaved(id, usage.Name, usage.Path).Icon;
        if (icon != null) iconsSent.Add(id);
        return icon;
    }

    void Note(string text) => Send(new { type = "note", text });
    void Error(string text) { if (ready) Send(new { type = "error", text }); }
    void Send(object message) => shell.Send(JsonSerializer.Serialize(message));

    async Task Guard(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Error(ex.Message); } // last stop before the page: whatever failed, the user has to see it
    }
}
