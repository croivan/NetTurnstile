using System.Text.Json;

namespace NetTurnstile.Core;

public sealed record AppSettings
{
    public string Theme { get; init; } = "system"; // system, light, dark
    public bool CloseToTray { get; init; }
    public bool NotifyNew { get; init; } = true;
    public bool Bits { get; init; }
    public bool Compact { get; init; }
    public string SortKey { get; init; } = "today"; // name, down, up, today, conns
    public bool SortDesc { get; init; } = true;
    public int ChartRange { get; init; } = 300; // seconds
    public double MonthlyLimitGb { get; init; } // 0 = no limit
    public int KeepDays { get; init; } = 90; // 0 = forever

    /// <summary>Remember which servers each app connected to.</summary>
    public bool KeepConnections { get; init; } = true;

    /// <summary>The last limit warning shown, as "2026-12:80", so each level is announced once a month.</summary>
    public string LimitAlert { get; init; } = "";

    public bool CheckUpdates { get; init; } = true;

    /// <summary>When GitHub was last asked for the newest version, in UTC.</summary>
    public DateTime? UpdateChecked { get; init; }

    /// <summary>The newest version GitHub reported, and the one a notification was already shown for.</summary>
    public string UpdateSeen { get; init; } = "";
    public string UpdateNotified { get; init; } = "";

    /// <summary>Left, top, width, height and 1 when maximized.</summary>
    public int[]? Window { get; init; }

    static string FileIn(string dir) => Path.Combine(dir, "settings.json");

    public static AppSettings Load(string dir)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FileIn(dir))) ?? new(); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return new(); }
    }

    public void Save(string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(FileIn(dir), JsonSerializer.Serialize(this));
    }
}
