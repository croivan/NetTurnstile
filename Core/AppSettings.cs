using System.Text.Json;

namespace NetTurnstile.Core;

public sealed record AppSettings
{
    public string Theme { get; init; } = "system"; // system, light, dark
    public bool CloseToTray { get; init; }
    public bool NotifyNew { get; init; } = true;
    public bool Bits { get; init; }

    static string FileIn(string dir) => Path.Combine(dir, "postavke.json");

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
