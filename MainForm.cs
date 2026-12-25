using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using NetTurnstile.Core;
using NetTurnstile.Windows;

namespace NetTurnstile;

public sealed class MainForm : Form
{
    static string DataDir => Program.DataDir;

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly NotifyIcon tray = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly WindowsAppResolver resolver = new();
    readonly TrafficMonitor monitor;
    readonly ITrafficSource source = new EtwTrafficSource();
    readonly IBlocker blocker = new FirewallBlocker();
    readonly HashSet<string> iconsSent = [];
    readonly ConcurrentQueue<string> newApps = new();
    readonly bool startInTray;
    AppSettings settings = AppSettings.Load(DataDir);
    volatile CountryData? countries;
    string? expanded;
    bool ready, sendFull = true, exiting, wasShown, maximizeOnShow, byCountry, endingBlocks, updatingCountries, checkingUpdate;
    int ticks;

    public MainForm(bool startInTray)
    {
        this.startInTray = startInTray;
        monitor = new TrafficMonitor(resolver, new UsageStore(DataDir), DataDir, TimeProvider.System) { Locate = ip => countries?.Find(ip), KeepConnections = settings.KeepConnections };
        Text = "NetTurnstile";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        MinimumSize = new Size(720, 480);
        PlaceWindow();
        Controls.Add(web);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => ShowWindow());
        menu.Items.Add("Exit", null, (_, _) => Quit());
        (tray.Icon, tray.Text, tray.ContextMenuStrip, tray.Visible) = (Icon, "NetTurnstile", menu, true);
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        tray.BalloonTipClicked += (_, _) => ShowWindow();

        Load += async (_, _) => await Guard(StartAsync);
        timer.Tick += (_, _) => OnTick();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        ApplyTheme();
    }

    /// <summary>Opens where it was last time, unless that screen is gone.</summary>
    void PlaceWindow()
    {
        var saved = settings.Window is [var x, var y, var w, var h, _] ? new Rectangle(x, y, w, h) : Rectangle.Empty;
        if (saved.Width >= MinimumSize.Width && saved.Height >= MinimumSize.Height && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = saved;
            maximizeOnShow = settings.Window![4] == 1;
        }
        else
        {
            ClientSize = new Size(1120, 760);
            StartPosition = FormStartPosition.CenterScreen;
        }
        if (startInTray) WindowState = FormWindowState.Minimized;
        else { wasShown = true; if (maximizeOnShow) WindowState = FormWindowState.Maximized; }
    }

    void RememberWindow()
    {
        if (!wasShown || WindowState == FormWindowState.Minimized) return;
        var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        settings = settings with { Window = [r.X, r.Y, r.Width, r.Height, WindowState == FormWindowState.Maximized ? 1 : 0] };
        settings.Save(DataDir);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyTheme(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        RememberWindow();
        if (settings.CloseToTray && !exiting && ready && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        timer.Stop();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        tray.Visible = false;
        source.Dispose();
        monitor.Save();
        monitor.SaveConnections();
    }

    public void Quit() { exiting = true; Close(); }

    public void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = !wasShown && maximizeOnShow ? FormWindowState.Maximized : FormWindowState.Normal;
        wasShown = true;
        Activate();
    }

    void OnPreferenceChanged(object s, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General) BeginInvoke(ApplyTheme); }

    /// <summary>The page follows its own colour scheme, but Windows draws the title bar and has to be told separately.</summary>
    void ApplyTheme()
    {
        var dark = settings.Theme == "dark" || settings.Theme != "light" &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        BackColor = web.DefaultBackgroundColor = dark ? Color.FromArgb(11, 11, 11) : Color.FromArgb(249, 249, 249);
        if (IsHandleCreated) { var on = dark ? 1 : 0; _ = DwmSetWindowAttribute(Handle, 20 /* USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int)); }
        if (web.CoreWebView2 != null)
            web.CoreWebView2.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    async Task StartAsync()
    {
        monitor.Load();
        monitor.Prune(settings.KeepDays);
        _ = Task.Run(LoadCountries);
        CoreWebView2EnvironmentOptions? options = null;
#if DEBUG // lets a test script drive the page; release builds never open this port
        if (Environment.GetEnvironmentVariable("NETTURNSTILE_DEBUG_PORT") is { } port)
            options = new CoreWebView2EnvironmentOptions($"--remote-debugging-port={int.Parse(port)} --remote-allow-origins=*");
#endif
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "WebView2"), options);
        await web.EnsureCoreWebView2Async(env);
        ApplyTheme();
        var s = web.CoreWebView2.Settings;
        s.AreDevToolsEnabled = s.AreDefaultContextMenusEnabled = s.IsStatusBarEnabled = s.AreBrowserAcceleratorKeysEnabled = false;
        web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        web.CoreWebView2.WebMessageReceived += async (_, e) =>
        {
            var json = e.WebMessageAsJson;
            await Task.Yield(); // a file dialog must not open inside the browser's own event
            await Guard(() => HandleAsync(json));
        };
        using var html = new StreamReader(typeof(MainForm).Assembly.GetManifestResourceStream("index.html")!);
        web.CoreWebView2.NavigateToString(await html.ReadToEndAsync());

        monitor.NewApp += newApps.Enqueue;
        source.Traffic += monitor.OnTraffic;
        source.NameResolved += monitor.OnName;
        source.ProcessExited += monitor.OnExit;
        source.Failed += m => BeginInvoke(() => Send(new { type = "error", text = "Traffic monitoring stopped: " + m }));
        if (!Program.TestCopy) source.Start(); // measuring belongs to the installed copy; two can't share it
        timer.Start();
        if (startInTray) Hide();
    }

    static string CountryFile => Path.Combine(DataDir, CountryData.FileName);

    /// <summary>Reading the list takes a moment, so the window does not wait for it.</summary>
    void LoadCountries()
    {
        // An updated copy in the data folder wins over the one that came with the app.
        countries = CountryData.Load(CountryFile, Path.Combine(AppContext.BaseDirectory, CountryData.FileName));
        if (IsHandleCreated) BeginInvoke(async () => { if (ready) await Guard(SendSettings); });
    }

    void OnTick()
    {
        monitor.Tick();
        ticks++;
        if (ticks % 5 == 0) _ = EndTimedBlocks();
        if (ticks % 600 == 20 && settings.CheckUpdates && UpdateCheckDue) _ = CheckForUpdateQuietly();
        if (ticks % 30 == 0) { monitor.Save(); WarnAboutLimit(); }
        if (ticks % 300 == 0) monitor.SaveConnections();
        if (ticks % 10 == 0) Announce();
        if (ticks % 3600 == 0) monitor.Prune(settings.KeepDays);
        var (down, up) = monitor.Speed;
        var tip = $"NetTurnstile\n↓ {Format.Rate(down, settings.Bits)}   ↑ {Format.Rate(up, settings.Bits)}";
        if (tray.Text != tip) tray.Text = tip;
        if (ready && Visible && WindowState != FormWindowState.Minimized) SendData(); else sendFull = true;
    }

    /// <summary>Groups new apps into one notification instead of a burst.</summary>
    void Announce()
    {
        var names = new List<string>();
        while (newApps.TryDequeue(out var n)) names.Add(n);
        if (names.Count == 0 || !settings.NotifyNew) return;
        var text = string.Join(", ", names.Take(4)) + (names.Count > 4 ? $" and {names.Count - 4} more" : "");
        tray.ShowBalloonTip(8000, names.Count == 1 ? "New app on the network" : "New apps on the network", text, ToolTipIcon.Info);
    }

    /// <summary>Warns once at 80% and once at 100% of the monthly limit.</summary>
    void WarnAboutLimit()
    {
        if (settings.MonthlyLimitGb <= 0) return;
        var (down, up) = monitor.MonthTotal();
        double used = down + up, limit = settings.MonthlyLimitGb * 1e9;
        var level = used >= limit ? 100 : used >= limit * 0.8 ? 80 : 0;
        var month = DateTime.Now.ToString("yyyy-MM");
        if (level == 0 || settings.LimitAlert == $"{month}:{level}" || settings.LimitAlert == $"{month}:100") return;
        settings = settings with { LimitAlert = $"{month}:{level}" };
        settings.Save(DataDir);
        tray.ShowBalloonTip(10000, level == 100 ? "Monthly data limit reached" : "Close to your monthly data limit",
            $"{Format.Size(used)} of {Format.Size(limit)} used this month.", ToolTipIcon.Warning);
    }

    async Task EndTimedBlocks()
    {
        if (endingBlocks) return;
        endingBlocks = true;
        try
        {
            var ended = await Task.Run(() => blocker.RemoveExpired(DateTimeOffset.UtcNow));
            if (ended.Count == 0) return;
            var names = string.Join(", ", ended.Select(r => r.Name));
            await SendRules($"Block ended: {names}");
            tray.ShowBalloonTip(8000, ended.Count == 1 ? "Block ended" : "Blocks ended", $"No longer blocked: {names}", ToolTipIcon.Info);
        }
        catch (Exception ex) // runs on a timer with nobody waiting for it; the next round tries again
        {
            if (ready) Send(new { type = "error", text = "A timed block could not be removed: " + ex.Message });
        }
        finally { endingBlocks = false; }
    }

    static readonly Version Current = Version.Parse(Application.ProductVersion.Split('+')[0]);

    /// <summary>The newer version GitHub reported, if there is one.</summary>
    string? NewVersion => Version.TryParse(settings.UpdateSeen, out var seen) && seen > Current ? seen.ToString() : null;

    /// <summary>Once a day. A check dated in the future means the clock was changed, so that one does not count.</summary>
    bool UpdateCheckDue => settings.UpdateChecked is not { } last || last < DateTime.UtcNow.AddDays(-1) || last > DateTime.UtcNow;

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
            settings = settings with { UpdateChecked = DateTime.UtcNow, UpdateSeen = latest?.ToString() ?? "" };
            if (NewVersion is { } found && settings.UpdateNotified != found)
            {
                settings = settings with { UpdateNotified = found };
                tray.ShowBalloonTip(10000, "A new version is available", $"NetTurnstile {found} is ready to download. Open NetTurnstile to get it.", ToolTipIcon.Info);
            }
            settings.Save(DataDir);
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
        catch (Exception ex) // runs on a timer with nobody waiting for it
        {
            if (ready) Send(new { type = "error", text = "Checking for a new version failed: " + ex.Message });
        }
    }

    void SendData()
    {
        Send(monitor.Snapshot(expanded, iconsSent, sendFull, byCountry));
        sendFull = false;
    }

    static readonly int[] BlockMinutes = [0, 60, 240, 480, 1440, 10080];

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

    async Task HandleAsync(string json)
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
                var app = monitor.Find(Field("id")) ?? throw new InvalidOperationException("App not found.");
                var appUntil = Until();
                await Task.Run(() => blocker.BlockApp(app.Path, app.Name, appUntil));
                await SendRules(Blocked(app.Name, appUntil)); break;
            case "blockFile": await BlockChosenFile(); break;
            case "blockIp":
                var ip = Field("address"); var ipUntil = Until();
                await Task.Run(() => blocker.BlockAddress(ip, ipUntil));
                await SendRules(Blocked(ip.Trim(), ipUntil)); break;
            case "blockCountry":
                var code = Field("code").ToUpperInvariant(); var landUntil = Until();
                var data = countries ?? throw new InvalidOperationException("Country data isn’t installed. Download it in Settings.");
                var land = CountryName(code);
                var kept = await Task.Run(() => blocker.BlockCountry(code, land, data.RangesOf(code), landUntil));
                await SendRules(Blocked(land, landUntil) + (kept == 0 ? "" : kept == 1 ? ". One address this PC needs stays reachable." : $". {kept} addresses this PC needs stay reachable."));
                break;
            case "updateCountries": await UpdateCountries(); break;
            case "checkUpdate": await CheckForUpdate(true); break;
            // Through Explorer the browser opens with the user's own rights, not with this app's administrator rights.
            case "openUpdate": Explorer($"\"{UpdateCheck.ReleasesPage}\""); break;
            case "unblock": var id = Arg(); await Task.Run(() => blocker.Unblock(id)); await SendRules("Unblocked"); break;
            case "unblockAll":
                var removed = 0;
                try { await Task.Run(() => { foreach (var r in blocker.List()) { blocker.Unblock(r.Id); removed++; } }); }
                finally { await SendRules(removed > 0 ? $"Removed {removed} blocks" : null); }
                break;
            case "set":
                try { await Change(value.GetProperty("key").GetString()!, value.GetProperty("to")); }
                finally { await SendSettings(); } // puts a switch back if the change failed
                break;
            case "history": SendHistory(value.GetInt32()); break;
            case "connHistory": await SendConnections(Field("id"), Field("period")); break;
            case "copy": var text = Arg(); if (text.Length is > 0 and <= 4096) { Clipboard.SetText(text); Note("Copied"); } break;
            case "reveal":
                var where = monitor.Find(Arg())?.Path;
                if (!File.Exists(where)) throw new InvalidOperationException("The program is no longer at that location.");
                Explorer($"/select,\"{where}\""); break;
            case "openData": Explorer($"\"{DataDir}\""); break;
            case "exportCsv": ExportCsv(); break;
            case "clearHistory": monitor.ClearHistory(); monitor.Save(); SendData(); Note("History deleted"); break;
            case "resetSettings":
                settings = new AppSettings { Window = settings.Window, UpdateChecked = settings.UpdateChecked, UpdateSeen = settings.UpdateSeen, UpdateNotified = settings.UpdateNotified };
                monitor.KeepConnections = settings.KeepConnections;
                settings.Save(DataDir); ApplyTheme(); await SendSettings(); Note("Default settings restored"); break;
        }
    }

    static void Explorer(string arguments) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), arguments))?.Dispose();

    async Task BlockChosenFile()
    {
        using var pick = new OpenFileDialog { Title = "Choose a program to block", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        var path = Path.GetFullPath(pick.FileName);
        var info = resolver.FromSaved(path.ToLowerInvariant(), Path.GetFileNameWithoutExtension(path), path);
        await Task.Run(() => blocker.BlockApp(info.Path, info.Name, null));
        await SendRules($"Blocked: {info.Name}");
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
                foreach (var rule in blocker.List().Where(r => r.Kind == "country"))
                {
                    blocker.Unblock(rule.Id);
                    blocker.BlockCountry(rule.Value, rule.Name, fresh.RangesOf(rule.Value), rule.Until);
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

    void ExportCsv()
    {
        using var save = new SaveFileDialog
        {
            Title = "Export usage", Filter = "CSV file (*.csv)|*.csv", DefaultExt = "csv",
            FileName = $"NetTurnstile usage {DateTime.Now:yyyy-MM-dd}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        var rows = monitor.ExportCsv(save.FileName);
        Note($"Exported {rows} rows to {Path.GetFileName(save.FileName)}");
    }

    async Task Change(string key, JsonElement to)
    {
        if (key == "autostart") { var on = to.GetBoolean(); await Task.Run(() => Autostart.Set(on)); return; }
        if (key == "keepConnections")
        {
            // Switching it off also removes what was saved; a list of visited servers shouldn't outlive the choice not to keep one.
            var keep = monitor.KeepConnections = to.GetBoolean();
            if (!keep) await Task.Run(monitor.ClearConnections);
            settings = settings with { KeepConnections = keep };
            settings.Save(DataDir);
            if (!keep) Note("Connection history turned off and deleted");
            return;
        }
        settings = key switch
        {
            "theme" when to.GetString() is "system" or "light" or "dark" => settings with { Theme = to.GetString()! },
            "closeToTray" => settings with { CloseToTray = to.GetBoolean() },
            "notifyNew" => settings with { NotifyNew = to.GetBoolean() },
            "bits" => settings with { Bits = to.GetBoolean() },
            "compact" => settings with { Compact = to.GetBoolean() },
            "checkUpdates" => settings with { CheckUpdates = to.GetBoolean() },
            "sort" when to.GetProperty("key").GetString() is "name" or "down" or "up" or "today" or "conns" =>
                settings with { SortKey = to.GetProperty("key").GetString()!, SortDesc = to.GetProperty("desc").GetBoolean() },
            "chartRange" when to.GetInt32() is 60 or 300 or 900 or 3600 => settings with { ChartRange = to.GetInt32() },
            "monthlyLimitGb" when to.GetDouble() is >= 0 and <= 100000 => settings with { MonthlyLimitGb = Math.Round(to.GetDouble(), 1), LimitAlert = "" },
            "keepDays" when to.GetInt32() is 0 or 30 or 90 or 365 => settings with { KeepDays = to.GetInt32() },
            _ => throw new InvalidOperationException("Unknown setting."),
        };
        settings.Save(DataDir);
        if (key == "theme") ApplyTheme();
        if (key == "keepDays") monitor.Prune(settings.KeepDays);
    }

    async Task SendSettings()
    {
        var autostart = await Task.Run(() => Autostart.Enabled);
        Send(new
        {
            type = "settings", theme = settings.Theme, closeToTray = settings.CloseToTray, notifyNew = settings.NotifyNew, bits = settings.Bits,
            compact = settings.Compact, sortKey = settings.SortKey, sortDesc = settings.SortDesc, chartRange = settings.ChartRange,
            monthlyLimitGb = settings.MonthlyLimitGb, keepDays = settings.KeepDays, keepConnections = settings.KeepConnections, autostart, dataDir = DataDir,
            countryData = countries?.Date.ToString("yyyy-MM-dd"),
            checkUpdates = settings.CheckUpdates, update = NewVersion, updateChecked = settings.UpdateChecked?.ToString("o"),
            version = Application.ProductVersion.Split('+')[0],
        });
    }

    async Task SendRules(string? note = null)
    {
        var rules = await Task.Run(blocker.List);
        Send(new { type = "rules", rules = rules.Select(r => new { id = r.Id, kind = r.Kind, name = r.Name, value = r.Value, until = r.Until?.ToUnixTimeSeconds() }), note });
    }

    void SendHistory(int days)
    {
        days = days is 30 or 90 ? days : 7;
        var report = monitor.History(days);
        var (monthDown, monthUp) = monitor.MonthTotal();
        Send(new
        {
            type = "history", days,
            list = report.Days.Select(d => new { date = d.Date.ToString("yyyy-MM-dd"), down = d.Down, up = d.Up }),
            apps = report.Apps.OrderByDescending(a => a.Value.Down + a.Value.Up).Take(100).Select(a => new
            {
                id = a.Key, name = a.Value.Name, path = a.Value.Path, down = a.Value.Down, up = a.Value.Up,
                icon = iconsSent.Contains(a.Key) ? null : IconOnce(a.Key, a.Value),
            }),
            month = new { down = monthDown, up = monthUp, limit = settings.MonthlyLimitGb * 1e9 },
        });
    }

    const int ServersShown = 1000;

    /// <summary>The servers one app talked to. The period is "today", "yesterday", "7" or "30" days.</summary>
    async Task SendConnections(string id, string period)
    {
        var (skip, days) = period switch { "yesterday" => (1, 1), "7" => (0, 7), "30" => (0, 30), _ => (0, 1) };
        var seen = await Task.Run(() => monitor.Connections(id, skip, days));
        var geo = countries;
        Send(new
        {
            type = "connHistory", id, period, count = seen.Count,
            list = seen.OrderByDescending(s => s.Down + s.Up).Take(ServersShown).Select(s => new
            {
                host = s.Host, ip = s.Ip, ports = s.Ports, down = s.Down, up = s.Up, first = s.First, last = s.Last, hours = s.Hours,
                country = geo != null && IPAddress.TryParse(s.Ip, out var ip) ? geo.Find(ip) : null,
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

    void Send(object message)
    {
        if (!IsDisposed && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    async Task Guard(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) // last stop before the UI: whatever failed, the user has to see it
        {
            if (ready) Send(new { type = "error", text = ex.Message });
            else { MessageBox.Show("NetTurnstile could not start:\n" + ex.Message, "NetTurnstile", MessageBoxButtons.OK, MessageBoxIcon.Error); exiting = true; Close(); }
        }
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
