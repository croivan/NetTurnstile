using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using NetTurnstile.Core;

namespace NetTurnstile.Windows;

public sealed class WindowsAppResolver : IAppResolver
{
    readonly Dictionary<string, AppInfo> byPath = [];

    public AppInfo Resolve(int pid)
    {
        if (pid is 0 or 4) return new AppInfo("system", "Windows (sustav)", "", null, "Dio Windowsa, ne može se blokirati ovdje.");
        var path = GetPath(pid);
        if (path == null) return new AppInfo("unknown", "Nepoznata aplikacija", "", null, "Program se već zatvorio pa mu se ne zna putanja.");
        var id = path.ToLowerInvariant();
        if (byPath.TryGetValue(id, out var known)) return known;
        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(d)) name = d;
        }
        catch (FileNotFoundException) { }
        var locked = ProtectedReason(path);
        if (Path.GetFileName(id) == "svchost.exe") name = "Windows servisi";
        return byPath[id] = new AppInfo(id, name, path, Icon(path), locked);
    }

    /// <summary>Blocking these would cut DNS, Remote Desktop or sign-in, so the app refuses.</summary>
    public static string? ProtectedReason(string path)
    {
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!path.StartsWith(sys + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetFileName(path).ToLowerInvariant() is "svchost.exe" or "lsass.exe" or "services.exe" or "wininit.exe"
            ? "Zaštićeno: blokiranje bi prekinulo internet i RDP." : null;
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
