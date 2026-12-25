using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace NetTurnstile.Windows;

/// <summary>Starts NetTurnstile at sign-in through Task Scheduler, the only way to do it elevated without a prompt each time.</summary>
public static class Autostart
{
    const string TaskName = "NetTurnstile";

    public static bool Enabled => Run("/Query", "/TN", TaskName).code == 0;

    public static void Set(bool on)
    {
        if (!on)
        {
            if (Enabled) Check(Run("/Delete", "/TN", TaskName, "/F"));
            return;
        }
        var exe = Environment.ProcessPath!;
        // The task runs as administrator. From a folder any program can write to, malware could swap the exe and gain those rights.
        var safe = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\";
        if (!exe.StartsWith(safe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Automatsko pokretanje radi samo kad je NetTurnstile instaliran u mapu Program Files.");

        var user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><UserId>{user}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            Check(Run("/Create", "/TN", TaskName, "/XML", file, "/F"));
        }
        finally { File.Delete(file); }
    }

    static void Check((int code, string error) r)
    {
        if (r.code != 0) throw new InvalidOperationException("Windows nije prihvatio promjenu: " + r.error.Trim());
    }

    static (int code, string error) Run(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        _ = output.Result;
        return (p.ExitCode, error);
    }
}
