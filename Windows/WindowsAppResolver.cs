using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using NetTurnstile.Core;

namespace NetTurnstile.Windows;

public sealed class WindowsAppResolver : IAppResolver
{
    static readonly AppInfo SystemApp = new("system", "Windows (system)", "", null, "Part of Windows, can't be blocked here.");
    static readonly AppInfo Unknown = new("unknown", "Unknown app", "", null, "The program has already closed, so its location is unknown.");
    readonly Dictionary<string, AppInfo> byPath = [];
    readonly Lock gate = new(); // traffic arrives on its own thread while the window asks about saved apps

    public AppInfo Resolve(int pid)
    {
        if (pid is 0 or 4) return SystemApp;
        var path = GetPath(pid);
        return path == null ? Unknown : FromPath(path);
    }

    public AppInfo FromSaved(string id, string name, string path) =>
        id == SystemApp.Id ? SystemApp : path == "" ? Unknown : File.Exists(path) ? FromPath(path) : new AppInfo(id, name, path, null, "This program is no longer at its original location.");

    AppInfo FromPath(string path)
    {
        var id = path.ToLowerInvariant();
        lock (gate) if (byPath.TryGetValue(id, out var known)) return known;
        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(d)) name = d;
        }
        catch (FileNotFoundException) { }
        var locked = ProtectedReason(path);
        if (Path.GetFileName(id) == "svchost.exe") name = "Windows services";
        var info = new AppInfo(id, name, path, Icon(path), locked);
        lock (gate) return byPath[id] = info;
    }

    /// <summary>Blocking these would cut DNS, Remote Desktop or sign-in, so the app refuses.</summary>
    public static string? ProtectedReason(string path)
    {
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!path.StartsWith(sys + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetFileName(path).ToLowerInvariant() is "svchost.exe" or "lsass.exe" or "services.exe" or "wininit.exe"
            ? "Protected: blocking it would cut your internet and Remote Desktop." : null;
    }

    static string? Icon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            using var bmp = icon.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or ExternalException) { return null; }
    }

    static string? GetPath(int pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == 0) return null;
        try
        {
            var sb = new StringBuilder(2048); var len = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll")] static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(nint h, int flags, StringBuilder name, ref int size);
}
