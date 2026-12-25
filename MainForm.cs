using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using NetTurnstile.Core;
using NetTurnstile.Windows;

namespace NetTurnstile;

/// <summary>The window on Windows and its icon next to the clock. What the app does is in <see cref="Session"/>.</summary>
public sealed class MainForm : Form, IShell
{
    static string DataDir => Program.DataDir;

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly NotifyIcon tray = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly WindowsAppResolver resolver = new();
    readonly ITrafficSource source = new EtwTrafficSource();
    readonly Session session;
    readonly bool startInTray;
    bool exiting, wasShown, maximizeOnShow;

    public MainForm(bool startInTray)
    {
        this.startInTray = startInTray;
        session = new Session(this, resolver, new FirewallBlocker(), DataDir, Path.Combine(AppContext.BaseDirectory, CountryData.FileName), Version.Parse(Application.ProductVersion.Split('+')[0]));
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

        Load += async (_, _) =>
        {
            try { await StartAsync(); }
            catch (Exception ex) // without its page the window has nothing to show
            {
                MessageBox.Show("NetTurnstile could not start:\n" + ex.Message, "NetTurnstile", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Quit();
            }
        };
        timer.Tick += (_, _) => session.Tick();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        ApplyTheme(session.Settings.Theme);
    }

    /// <summary>Opens where it was last time, unless that screen is gone.</summary>
    void PlaceWindow()
    {
        var saved = session.Settings.Window is [var x, var y, var w, var h, _] ? new Rectangle(x, y, w, h) : Rectangle.Empty;
        if (saved.Width >= MinimumSize.Width && saved.Height >= MinimumSize.Height && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = saved;
            maximizeOnShow = session.Settings.Window![4] == 1;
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
        session.RememberWindow([r.X, r.Y, r.Width, r.Height, WindowState == FormWindowState.Maximized ? 1 : 0]);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyTheme(session.Settings.Theme); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        RememberWindow();
        if (session.Settings.CloseToTray && !exiting && session.Ready && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        timer.Stop();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        tray.Visible = false;
        source.Dispose();
        session.Save();
    }

    public void Quit() { exiting = true; Close(); }

    public void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = !wasShown && maximizeOnShow ? FormWindowState.Maximized : FormWindowState.Normal;
        wasShown = true;
        Activate();
    }

    async Task StartAsync()
    {
        session.Load();
        CoreWebView2EnvironmentOptions? options = null;
#if DEBUG // lets a test script drive the page; release builds never open this port
        if (Environment.GetEnvironmentVariable("NETTURNSTILE_DEBUG_PORT") is { } port)
            options = new CoreWebView2EnvironmentOptions($"--remote-debugging-port={int.Parse(port)} --remote-allow-origins=*");
#endif
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "WebView2"), options);
        await web.EnsureCoreWebView2Async(env);
        ApplyTheme(session.Settings.Theme);
        var s = web.CoreWebView2.Settings;
        s.AreDevToolsEnabled = s.AreDefaultContextMenusEnabled = s.IsStatusBarEnabled = s.AreBrowserAcceleratorKeysEnabled = false;
        web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        web.CoreWebView2.WebMessageReceived += async (_, e) =>
        {
            var json = e.WebMessageAsJson;
            await Task.Yield(); // a file dialog must not open inside the browser's own event
            await session.HandleAsync(json);
        };
        using var html = new StreamReader(typeof(MainForm).Assembly.GetManifestResourceStream("index.html")!);
        web.CoreWebView2.NavigateToString(await html.ReadToEndAsync());

        session.Connect(source);
        if (!Program.TestCopy) source.Start(); // measuring belongs to the installed copy; two can't share it
        timer.Start();
        if (startInTray) Hide();
    }

    void OnPreferenceChanged(object s, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General) BeginInvoke(() => ApplyTheme(session.Settings.Theme)); }

    // ---------- what the session asks of its window ----------

    public string Platform => "windows";
    public bool Showing => Visible && WindowState != FormWindowState.Minimized;
    public void Send(string json) { if (!IsDisposed && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson(json); }
    public void Post(Action work) { if (IsHandleCreated) BeginInvoke(work); }
    public void Notify(string title, string text, bool warning) => tray.ShowBalloonTip(warning ? 10000 : 8000, title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);

    public void ShowSpeed(string down, string up)
    {
        var tip = $"NetTurnstile\n↓ {down}   ↑ {up}";
        if (tray.Text != tip) tray.Text = tip;
    }

    /// <summary>The page follows its own colour scheme, but Windows draws the title bar and has to be told separately.</summary>
    public void ApplyTheme(string theme)
    {
        var dark = theme == "dark" || theme != "light" &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        BackColor = web.DefaultBackgroundColor = dark ? Color.FromArgb(11, 11, 11) : Color.FromArgb(249, 249, 249);
        if (IsHandleCreated) { var on = dark ? 1 : 0; _ = DwmSetWindowAttribute(Handle, 20 /* USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int)); }
        if (web.CoreWebView2 != null)
            web.CoreWebView2.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    public void Copy(string text) => Clipboard.SetText(text);

    // Through Explorer the browser opens with the user's own rights, not with this app's administrator rights.
    public void OpenPage(string address) => Explorer($"\"{address}\"");
    public void OpenFolder(string folder) => Explorer($"\"{folder}\"");
    public void Reveal(string path) => Explorer($"/select,\"{path}\"");

    static void Explorer(string arguments) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), arguments))?.Dispose();

    public AppInfo? PickProgram()
    {
        using var pick = new OpenFileDialog { Title = "Choose a program to block", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        if (pick.ShowDialog(this) != DialogResult.OK) return null;
        var path = Path.GetFullPath(pick.FileName);
        return resolver.FromSaved(path.ToLowerInvariant(), Path.GetFileNameWithoutExtension(path), path);
    }

    public string? PickCsvFile(string suggestedName)
    {
        using var save = new SaveFileDialog
        {
            Title = "Export usage", Filter = "CSV file (*.csv)|*.csv", DefaultExt = "csv", FileName = suggestedName,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        return save.ShowDialog(this) == DialogResult.OK ? save.FileName : null;
    }

    public bool StartsAtLogin => Autostart.Enabled;
    public void SetStartAtLogin(bool on) => Autostart.Set(on);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
