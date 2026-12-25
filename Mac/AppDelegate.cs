using NetTurnstile.Core;
using UniformTypeIdentifiers;
using UserNotifications;
using WebKit;

namespace NetTurnstile.Mac;

/// <summary>The window on macOS and its icon in the menu bar. What the app does is in <see cref="Session"/>.</summary>
sealed class AppDelegate : NSApplicationDelegate, IShell, INSWindowDelegate, IWKScriptMessageHandler, IWKNavigationDelegate
{
    static readonly CGSize Smallest = new(720, 480);

    readonly bool startHidden;
    readonly ITrafficSource source = new NettopSource();
    Session session = null!;
    NSWindow window = null!;
    WKWebView web = null!;
    NSStatusItem status = null!;
    NSMenuItem speed = null!;
    NSTimer? timer;

    public AppDelegate(bool startHidden) => this.startHidden = startHidden;

    public override void DidFinishLaunching(NSNotification notification)
    {
        var version = Version.Parse(NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString").ToString());
        session = new Session(this, new MacAppResolver(), null, Program.DataDir, Path.Combine(NSBundle.MainBundle.ResourcePath, CountryData.FileName), version);
        NSApplication.SharedApplication.MainMenu = MainMenu();
        MakeWindow();
        MakeStatusItem();
        ApplyTheme(session.Settings.Theme);
        session.Load();

        using var html = new StreamReader(typeof(AppDelegate).Assembly.GetManifestResourceStream("index.html")!);
        web.LoadHtmlString(html.ReadToEnd(), null!);
        session.Connect(source);
        source.Start();
        timer = NSTimer.CreateRepeatingTimer(1, _ => session.Tick());
        NSRunLoop.Main.AddTimer(timer, NSRunLoopMode.Common); // keeps counting while a menu is open or the window is being resized
        if (startHidden) NSApplication.SharedApplication.ActivationPolicy = NSApplicationActivationPolicy.Accessory;
        else ShowWindow();
        TestHook.Start(session, web);
    }

    void MakeWindow()
    {
        var setup = new WKWebViewConfiguration { WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore };
        setup.UserContentController.AddScriptMessageHandler(this, "app");
        web = new WKWebView(CGRect.Empty, setup) { NavigationDelegate = this };
        web.SetValueForKey(NSNumber.FromBoolean(false), new NSString("drawsBackground")); // the window's own colour shows until the page is there
        window = new NSWindow(new CGRect(0, 0, 1120, 760), NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable, NSBackingStore.Buffered, false)
        {
            Title = "NetTurnstile", ContentMinSize = Smallest, ContentView = web, Delegate = this, TabbingMode = NSWindowTabbingMode.Disallowed,
        };
        window.ReleaseWhenClosed(false);
        // Opens where it was last time, unless that screen is gone.
        var saved = session.Settings.Window is [var x, var y, var w, var h, _] ? new CGRect(x, y, w, h) : CGRect.Empty;
        if (saved.Width >= Smallest.Width && saved.Height >= Smallest.Height && NSScreen.Screens.Any(s => s.VisibleFrame.IntersectsWith(saved))) window.SetFrame(saved, false);
        else window.Center();
    }

    void MakeStatusItem()
    {
        status = NSStatusBar.SystemStatusBar.CreateStatusItem(NSStatusItemLength.Square);
        var image = NSImage.GetSystemSymbol("arrow.up.arrow.down", "NetTurnstile")!;
        image.Template = true;
        status.Button!.Image = image;
        var menu = new NSMenu { AutoEnablesItems = false };
        speed = new NSMenuItem("NetTurnstile") { Enabled = false };
        menu.AddItem(speed);
        menu.AddItem(NSMenuItem.SeparatorItem);
        menu.AddItem(new NSMenuItem("Open NetTurnstile", (_, _) => ShowWindow()));
        menu.AddItem(new NSMenuItem("Quit", (_, _) => NSApplication.SharedApplication.Terminate(this)));
        status.Menu = menu;
    }

    /// <summary>The menus a Mac app is expected to have. Without the Edit menu, copying and pasting by keyboard would not work in the page.</summary>
    static NSMenu MainMenu()
    {
        static NSMenuItem Item(string title, string action, string key, NSEventModifierMask modifiers = NSEventModifierMask.CommandKeyMask) =>
            new(title, new ObjCRuntime.Selector(action), key) { KeyEquivalentModifierMask = modifiers };
        static NSMenuItem Sub(string title, params NSMenuItem[] items)
        {
            var menu = new NSMenu(title);
            foreach (var item in items) menu.AddItem(item);
            return new NSMenuItem(title) { Submenu = menu };
        }
        var bar = new NSMenu();
        bar.AddItem(Sub("NetTurnstile",
            Item("About NetTurnstile", "orderFrontStandardAboutPanel:", ""), NSMenuItem.SeparatorItem,
            Item("Hide NetTurnstile", "hide:", "h"), Item("Hide Others", "hideOtherApplications:", "h", NSEventModifierMask.CommandKeyMask | NSEventModifierMask.AlternateKeyMask),
            Item("Show All", "unhideAllApplications:", ""), NSMenuItem.SeparatorItem, Item("Quit NetTurnstile", "terminate:", "q")));
        bar.AddItem(Sub("Edit", Item("Undo", "undo:", "z"), Item("Redo", "redo:", "z", NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ShiftKeyMask), NSMenuItem.SeparatorItem,
            Item("Cut", "cut:", "x"), Item("Copy", "copy:", "c"), Item("Paste", "paste:", "v"), Item("Select All", "selectAll:", "a")));
        var windows = Sub("Window", Item("Minimize", "performMiniaturize:", "m"), Item("Zoom", "performZoom:", ""), Item("Close", "performClose:", "w"));
        bar.AddItem(windows);
        NSApplication.SharedApplication.WindowsMenu = windows.Submenu!;
        return bar;
    }

    void ShowWindow()
    {
        NSApplication.SharedApplication.ActivationPolicy = NSApplicationActivationPolicy.Regular; // back in the Dock
        window.MakeKeyAndOrderFront(this);
        NSApplication.SharedApplication.Activate();
    }

    public override bool ApplicationShouldHandleReopen(NSApplication sender, bool hasVisibleWindows) { ShowWindow(); return true; }

    [Export("windowShouldClose:")]
    public bool WindowShouldClose(NSObject sender)
    {
        RememberWindow();
        if (session.Settings.CloseToTray && session.Ready)
        {
            window.OrderOut(this);
            NSApplication.SharedApplication.ActivationPolicy = NSApplicationActivationPolicy.Accessory; // only the icon in the menu bar is left
        }
        else NSApplication.SharedApplication.Terminate(this);
        return false;
    }

    void RememberWindow()
    {
        if (window.IsMiniaturized || (window.StyleMask & NSWindowStyle.FullScreenWindow) != 0) return;
        var r = window.Frame;
        session.RememberWindow([(int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, 0]);
    }

    public override void WillTerminate(NSNotification notification)
    {
        timer?.Invalidate();
        if (window.IsVisible) RememberWindow();
        source.Dispose();
        session.Save();
    }

    // ---------- the page ----------

    [Export("userContentController:didReceiveScriptMessage:")]
    public void DidReceiveScriptMessage(WKUserContentController controller, WKScriptMessage message)
    {
        if (message.Body is not NSString json) return;
        var text = json.ToString();
        BeginInvokeOnMainThread(async () => await session.HandleAsync(text)); // a file dialog must not open inside the browser's own event
    }

    /// <summary>Only the app's own page is shown, never a site.</summary>
    [Export("webView:decidePolicyForNavigationAction:decisionHandler:")]
    public void DecidePolicy(WKWebView view, WKNavigationAction action, Action<WKNavigationActionPolicy> decide) =>
        decide(action.Request.Url?.AbsoluteString == "about:blank" ? WKNavigationActionPolicy.Allow : WKNavigationActionPolicy.Cancel);

    /// <summary>macOS may end the page's process when memory is short. A new page says "ready" and gets everything again.</summary>
    [Export("webViewWebContentProcessDidTerminate:")]
    public void ContentProcessDidTerminate(WKWebView view)
    {
        using var html = new StreamReader(typeof(AppDelegate).Assembly.GetManifestResourceStream("index.html")!);
        view.LoadHtmlString(html.ReadToEnd(), null!);
    }

    // ---------- what the session asks of its window ----------

    public string Platform => "mac";
    public bool Showing => window.IsVisible && (window.OcclusionState & NSWindowOcclusionState.Visible) != 0;
    public void Send(string json) => web.EvaluateJavaScript($"receive({json})", null!);
    public void Post(Action work) => BeginInvokeOnMainThread(work);

    public void ShowSpeed(string down, string up) => speed.Title = $"↓ {down}   ↑ {up}";

    public async void Notify(string title, string text, bool warning)
    {
        try
        {
            var center = UNUserNotificationCenter.Current;
            // macOS asks the user the first time and remembers the answer.
            var (allowed, _) = await center.RequestAuthorizationAsync(UNAuthorizationOptions.Alert);
            if (!allowed) return;
            using var content = new UNMutableNotificationContent { Title = title, Body = text };
            await center.AddNotificationRequestAsync(UNNotificationRequest.FromIdentifier(Guid.NewGuid().ToString(), content, null));
        }
        catch (NSErrorException) { } // a copy that is not signed may not show notifications; everything else still works
    }

    public void ApplyTheme(string theme)
    {
        window.Appearance = theme switch { "dark" => NSAppearance.GetAppearance(NSAppearance.NameDarkAqua), "light" => NSAppearance.GetAppearance(NSAppearance.NameAqua), _ => null };
    }

    public void Copy(string text)
    {
        NSPasteboard.GeneralPasteboard.ClearContents();
        NSPasteboard.GeneralPasteboard.SetStringForType(text, NSPasteboardType.String.GetConstant()!);
    }

    public void OpenPage(string address) => NSWorkspace.SharedWorkspace.OpenUrl(new NSUrl(address));
    public void OpenFolder(string folder) => NSWorkspace.SharedWorkspace.OpenUrl(NSUrl.CreateFileUrl(folder, true, null));
    public void Reveal(string path) => NSWorkspace.SharedWorkspace.ActivateFileViewer([NSUrl.CreateFileUrl(path, null)]);
    public AppInfo? PickProgram() => null; // nothing can be blocked on macOS yet, so the page does not ask

    public string? PickCsvFile(string suggestedName)
    {
        using var panel = NSSavePanel.SavePanel;
        panel.Title = "Export usage";
        panel.NameFieldStringValue = suggestedName;
        panel.AllowedContentTypes = [UTTypes.CommaSeparatedText];
        return panel.RunModal() == (nint)(long)NSModalResponse.OK ? panel.Url?.Path : null;
    }

    public bool StartsAtLogin => LoginItem.Enabled;
    public void SetStartAtLogin(bool on) => LoginItem.Set(on);
}
