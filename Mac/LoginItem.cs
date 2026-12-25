using System.Security;

namespace NetTurnstile.Mac;

/// <summary>
/// Opens the app at login through a launch agent, a small file macOS reads when the user logs in.
/// The newer way, SMAppService, wants an app signed with a developer account.
/// </summary>
static class LoginItem
{
    const string Label = "io.github.croivan.netturnstile";

    static string Agent => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/LaunchAgents", Label + ".plist");

    /// <summary>False as well when the file starts a copy of the app somewhere else, because this one would not open.</summary>
    public static bool Enabled
    {
        get
        {
            try { return File.ReadAllText(Agent) == Contents(); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        }
    }

    public static void Set(bool on)
    {
        if (!on) { File.Delete(Agent); return; }
        // macOS runs a downloaded app from a random read-only place until it has been moved with the Finder.
        if (Environment.ProcessPath!.Contains("/AppTranslocation/", StringComparison.Ordinal) || Environment.ProcessPath.StartsWith("/Volumes/", StringComparison.Ordinal))
            throw new InvalidOperationException("Move NetTurnstile to the Applications folder first, then open it from there.");
        Directory.CreateDirectory(Path.GetDirectoryName(Agent)!);
        File.WriteAllText(Agent, Contents());
    }

    static string Contents() => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key>
            <string>{Label}</string>
            <key>ProgramArguments</key>
            <array>
                <string>{SecurityElement.Escape(Environment.ProcessPath!)}</string>
                <string>--tray</string>
            </array>
            <key>RunAtLoad</key>
            <true/>
            <key>ProcessType</key>
            <string>Interactive</string>
        </dict>
        </plist>

        """;
}
