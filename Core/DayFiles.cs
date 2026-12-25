using System.Globalization;
using System.Text.Json;

namespace NetTurnstile.Core;

/// <summary>One JSON file per day in a folder, named like usage-2026-01-15.json.</summary>
public sealed class DayFiles<T>(string dir, string prefix) where T : class
{
    const string DateFormat = "yyyy-MM-dd";

    string FileFor(DateOnly day) => Path.Combine(dir, prefix + day.ToString(DateFormat, CultureInfo.InvariantCulture) + ".json");

    /// <summary>Returns null when the day has no file. A file that can't be understood is set aside, not deleted.</summary>
    public T? Read(DateOnly day)
    {
        var file = FileFor(day);
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (JsonException) { File.Move(file, file + ".invalid", true); return null; }
    }

    public void Write(DateOnly day, T value)
    {
        Directory.CreateDirectory(dir);
        var file = FileFor(day);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value));
        File.Move(file + ".tmp", file, true);
    }

    /// <summary>Every day that has a file, oldest first.</summary>
    public List<DateOnly> Days()
    {
        var days = new List<DateOnly>();
        if (!Directory.Exists(dir)) return days;
        foreach (var file in Directory.EnumerateFiles(dir, prefix + "*.json"))
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file)[prefix.Length..], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                days.Add(day);
        days.Sort();
        return days;
    }

    public int Delete(Func<DateOnly, bool> which)
    {
        var gone = Days().Where(which).ToList();
        foreach (var day in gone) File.Delete(FileFor(day));
        return gone.Count;
    }
}
