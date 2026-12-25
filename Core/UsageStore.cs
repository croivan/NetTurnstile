using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NetTurnstile.Core;

public sealed record Usage(string Name, string Path, long Down, long Up);

public sealed record DayTotal(DateOnly Date, long Down, long Up);

public sealed record UsageReport(IReadOnlyList<DayTotal> Days, IReadOnlyDictionary<string, Usage> Apps);

/// <summary>Keeps one small file per day. Use it from one thread.</summary>
public sealed class UsageStore(string dir)
{
    const string Prefix = "usage-", DateFormat = "yyyy-MM-dd";
    static readonly IReadOnlyDictionary<string, Usage> Nothing = new Dictionary<string, Usage>();

    // A day that has ended never changes, so it is read once.
    readonly Dictionary<DateOnly, IReadOnlyDictionary<string, Usage>> ended = [];

    string FileFor(DateOnly day) => Path.Combine(dir, Prefix + day.ToString(DateFormat, CultureInfo.InvariantCulture) + ".json");

    public IReadOnlyDictionary<string, Usage> Read(DateOnly day, bool hasEnded)
    {
        if (hasEnded && ended.TryGetValue(day, out var known)) return known;
        var usage = Nothing;
        var file = FileFor(day);
        if (File.Exists(file))
            try { usage = JsonSerializer.Deserialize<Dictionary<string, Usage>>(File.ReadAllText(file)) ?? Nothing; }
            catch (JsonException) { File.Move(file, file + ".invalid", true); }
        if (hasEnded) ended[day] = usage;
        return usage;
    }

    public void Write(DateOnly day, IReadOnlyDictionary<string, Usage> usage)
    {
        Directory.CreateDirectory(dir);
        var file = FileFor(day);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(usage));
        File.Move(file + ".tmp", file, true);
        ended.Remove(day);
    }

    /// <summary>Every day that has a file, oldest first.</summary>
    public List<DateOnly> Days()
    {
        var days = new List<DateOnly>();
        if (!Directory.Exists(dir)) return days;
        foreach (var file in Directory.EnumerateFiles(dir, Prefix + "*.json"))
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file)[Prefix.Length..], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                days.Add(day);
        days.Sort();
        return days;
    }

    public int Delete(Func<DateOnly, bool> which)
    {
        var gone = Days().Where(which).ToList();
        foreach (var day in gone) File.Delete(FileFor(day));
        ended.Clear();
        return gone.Count;
    }

    /// <summary>One row per app per day. Returns the number of rows written.</summary>
    public static int WriteCsv(string file, IEnumerable<(DateOnly Day, IReadOnlyDictionary<string, Usage> Apps)> days)
    {
        var rows = 0;
        using var csv = new StreamWriter(file, false, new UTF8Encoding(true)); // the mark makes Excel read names correctly
        csv.WriteLine("Date,App,Path,Download (bytes),Upload (bytes),Total (bytes)");
        foreach (var (day, apps) in days)
            foreach (var u in apps.Values.OrderByDescending(u => u.Down + u.Up))
            {
                csv.WriteLine(string.Join(',', day.ToString(DateFormat, CultureInfo.InvariantCulture), Cell(u.Name), Cell(u.Path),
                    u.Down.ToString(CultureInfo.InvariantCulture), u.Up.ToString(CultureInfo.InvariantCulture), (u.Down + u.Up).ToString(CultureInfo.InvariantCulture)));
                rows++;
            }
        return rows;
    }

    static string Cell(string text)
    {
        // App names come from other programs' files. A spreadsheet would run one that starts like a formula.
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : '"' + text.Replace("\"", "\"\"") + '"';
    }
}
