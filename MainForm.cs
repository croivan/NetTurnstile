using System.Collections.Concurrent;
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
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetTurnstile");

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly NotifyIcon tray = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly TrafficMonitor monitor = new(new WindowsAppResolver(), DataDir);
    readonly ITrafficSource source = new EtwTrafficSource();
    readonly IBlocker blocker = new FirewallBlocker();
    readonly HashSet<string> iconsSent = [];
    readonly ConcurrentQueue<string> newApps = new();
    readonly bool startInTray;
    AppSettings settings = AppSettings.Load(DataDir);
    string? expanded;
    bool ready, sendFull = true, exiting;
    int ticks;

    public MainForm(bool startInTray)
    {
        this.startInTray = startInTray;
        Text = "NetTurnstile";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        ClientSize = new Size(1120, 760);
        MinimumSize = new Size(720, 480);
        StartPosition = FormStartPosition.CenterScreen;
        if (startInTray) WindowState = FormWindowState.Minimized;
        Controls.Add(web);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Otvori", null, (_, _) => ShowWindow());
        menu.Items.Add("Izlaz", null, (_, _) => { exiting = true; Close(); });
        (tray.Icon, tray.Text, tray.ContextMenuStrip, tray.Visible) = (Icon, "NetTurnstile", menu, true);
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        tray.BalloonTipClicked += (_, _) => ShowWindow();

        Load += async (_, _) => await Guard(StartAsync);
        timer.Tick += (_, _) => OnTick();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        ApplyTheme();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyTheme(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (settings.CloseToTray && !exiting && ready && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        timer.Stop();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        tray.Visible = false;
        source.Dispose();
        monitor.Save();
    }

    public void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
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
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "WebView2"));
        await web.EnsureCoreWebView2Async(env);
        ApplyTheme();
        var s = web.CoreWebView2.Settings;
        s.AreDevToolsEnabled = s.AreDefaultContextMenusEnabled = s.IsStatusBarEnabled = s.AreBrowserAcceleratorKeysEnabled = false;
        web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        web.CoreWebView2.WebMessageReceived += async (_, e) => { var json = e.WebMessageAsJson; await Guard(() => HandleAsync(json)); };
        using var html = new StreamReader(typeof(MainForm).Assembly.GetManifestResourceStream("index.html")!);
        web.CoreWebView2.NavigateToString(await html.ReadToEndAsync());

        monitor.NewApp += newApps.Enqueue;
        source.Traffic += monitor.OnTraffic;
        source.NameResolved += monitor.OnName;
        source.ProcessExited += monitor.OnExit;
        source.Failed += m => BeginInvoke(() => Send(new { type = "error", text = "Praćenje prometa je stalo: " + m }));
        source.Start();
        timer.Start();
        if (startInTray) Hide();
    }

    void OnTick()
    {
        monitor.Tick();
        if (++ticks % 30 == 0) monitor.Save();
        if (ticks % 10 == 0) Announce();
        if (ready && Visible && WindowState != FormWindowState.Minimized) SendData(); else sendFull = true;
    }

    /// <summary>Groups new apps into one notification instead of a burst.</summary>
    void Announce()
    {
        var names = new List<string>();
        while (newApps.TryDequeue(out var n)) names.Add(n);
        if (names.Count == 0 || !settings.NotifyNew) return;
        var text = string.Join(", ", names.Take(4)) + (names.Count > 4 ? $" i još {names.Count - 4}" : "");
        tray.ShowBalloonTip(8000, names.Count == 1 ? "Nova aplikacija na mreži" : "Nove aplikacije na mreži", text, ToolTipIcon.Info);
    }

    void SendData()
    {
        Send(monitor.Snapshot(expanded, iconsSent, sendFull));
        sendFull = false;
    }

    async Task HandleAsync(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string Arg() => root.GetProperty("value").GetString() ?? "";
        switch (root.GetProperty("cmd").GetString())
        {
            case "ready": ready = sendFull = true; iconsSent.Clear(); await SendSettings(); SendData(); await SendRules(); break;
            case "expand": expanded = root.GetProperty("value").GetString(); SendData(); break;
            case "blockApp":
                var app = monitor.Find(Arg()) ?? throw new InvalidOperationException("Aplikacija nije pronađena.");
                await Task.Run(() => blocker.BlockApp(app.Path, app.Name));
                await SendRules($"Blokirano: {app.Name}"); break;
            case "blockIp": var ip = Arg(); await Task.Run(() => blocker.BlockAddress(ip)); await SendRules($"Blokirano: {ip.Trim()}"); break;
            case "unblock": var id = Arg(); await Task.Run(() => blocker.Unblock(id)); await SendRules("Odblokirano"); break;
            case "set":
                var v = root.GetProperty("value");
                try { await Change(v.GetProperty("key").GetString()!, v.GetProperty("to")); }
                finally { await SendSettings(); } // puts a switch back if the change failed
                break;
        }
    }

    async Task Change(string key, JsonElement to)
    {
        if (key == "autostart") { var on = to.GetBoolean(); await Task.Run(() => Autostart.Set(on)); return; }
        settings = key switch
        {
            "theme" when to.GetString() is "system" or "light" or "dark" => settings with { Theme = to.GetString()! },
            "closeToTray" => settings with { CloseToTray = to.GetBoolean() },
            "notifyNew" => settings with { NotifyNew = to.GetBoolean() },
            "bits" => settings with { Bits = to.GetBoolean() },
            _ => throw new InvalidOperationException("Nepoznata postavka."),
        };
        settings.Save(DataDir);
        ApplyTheme();
    }

    async Task SendSettings()
    {
        var autostart = await Task.Run(() => Autostart.Enabled);
        Send(new { type = "settings", theme = settings.Theme, closeToTray = settings.CloseToTray, notifyNew = settings.NotifyNew, bits = settings.Bits, autostart, version = Application.ProductVersion.Split('+')[0] });
    }

    async Task SendRules(string? note = null)
    {
        var rules = await Task.Run(blocker.List);
        Send(new { type = "rules", rules = rules.Select(r => new { id = r.Id, kind = r.Kind, name = r.Name, value = r.Value }), note });
    }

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
            else { MessageBox.Show("NetTurnstile se ne može pokrenuti:\n" + ex.Message, "NetTurnstile", MessageBoxButtons.OK, MessageBoxIcon.Error); exiting = true; Close(); }
        }
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
