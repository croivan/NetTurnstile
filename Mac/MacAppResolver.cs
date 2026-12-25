using System.Runtime.InteropServices;
using System.Text;
using NetTurnstile.Core;

namespace NetTurnstile.Mac;

/// <summary>Finds out which app a process belongs to. The helpers inside an app bundle count as that app.</summary>
public sealed unsafe class MacAppResolver : IAppResolver
{
    static readonly AppInfo SystemApp = new("system", "macOS (system)", "", null, null);
    static readonly AppInfo Unknown = new("unknown", "Unknown app", "", null, null);

    readonly Dictionary<string, AppInfo> byPath = [];
    readonly Lock gate = new(); // traffic arrives on its own thread while the window asks about saved apps

    public AppInfo Resolve(int pid)
    {
        if (pid == 0) return SystemApp;
        var path = PathOf(pid);
        // Web pages in Safari, Mail and others are loaded by a process of WebKit. macOS knows which app it works for.
        if (path != null && path.Contains("/com.apple.WebKit.", StringComparison.Ordinal) && Responsible(pid) is var owner && owner > 0 && owner != pid)
            path = PathOf(owner) ?? path;
        return path == null ? Unknown : FromPath(Bundle(path));
    }

    public AppInfo FromSaved(string id, string name, string path) =>
        id == SystemApp.Id ? SystemApp : path == "" ? Unknown : Path.Exists(path) ? FromPath(path) : new AppInfo(id, name, path, null, null);

    /// <summary>"/Applications/Some.app" for anything inside it, however deep. Other programs are left as they are.</summary>
    static string Bundle(string path) => path.IndexOf(".app/", StringComparison.Ordinal) is var at and > 0 ? path[..(at + 4)] : path;

    AppInfo FromPath(string path)
    {
        lock (gate) if (byPath.TryGetValue(path, out var known)) return known;
        var info = new AppInfo(path, NameOf(path), path, Icon(path), null);
        lock (gate) return byPath[path] = info;
    }

    static string NameOf(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".app", StringComparison.Ordinal) ? name[..^4] : name;
    }

    /// <summary>The icon the Finder shows, 32 pixels wide.</summary>
    static string? Icon(string path)
    {
        const int Size = 32;
        using var pool = new NSAutoreleasePool(); // this runs on a thread that has none of its own
        using var image = NSWorkspace.SharedWorkspace.IconForFile(path);
        using var bitmap = new NSBitmapImageRep(0, Size, Size, 8, 4, true, false, NSColorSpace.DeviceRGB, 0, 0);
        NSGraphicsContext.GlobalSaveGraphicsState();
        try
        {
            NSGraphicsContext.CurrentContext = NSGraphicsContext.FromBitmap(bitmap);
            image.Draw(new CGRect(0, 0, Size, Size), CGRect.Empty, NSCompositingOperation.Copy, 1);
        }
        finally { NSGraphicsContext.GlobalRestoreGraphicsState(); }
        using var png = bitmap.RepresentationUsingTypeProperties(NSBitmapImageFileType.Png);
        return png == null ? null : "data:image/png;base64," + png.GetBase64EncodedString(NSDataBase64EncodingOptions.None);
    }

    static string? PathOf(int pid)
    {
        const int Longest = 4096; // PROC_PIDPATHINFO_MAXSIZE
        var buffer = stackalloc byte[Longest];
        var length = proc_pidpath(pid, buffer, Longest);
        return length > 0 ? Encoding.UTF8.GetString(buffer, length) : null;
    }

    /// <summary>The process that another one works for, or 0. Apple does not document this call, so it may be missing one day.</summary>
    static int Responsible(int pid)
    {
        try { return responsibility_get_pid_responsible_for_pid(pid); }
        catch (EntryPointNotFoundException) { return 0; }
    }

    [DllImport("/usr/lib/libproc.dylib")] static extern int proc_pidpath(int pid, byte* buffer, uint size);
    [DllImport("/usr/lib/libSystem.dylib")] static extern int responsibility_get_pid_responsible_for_pid(int pid);
}
