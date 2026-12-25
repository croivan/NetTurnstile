using System.Globalization;
using System.Text;

namespace NetTurnstile.Core;

public sealed record Usage(string Name, string Path, long Down, long Up);

public sealed record DayTotal(DateOnly Date, long Down, long Up);

public sealed record UsageReport(IReadOnlyList<DayTotal> Days, IReadOnlyDictionary<string, Usage> Apps);

/// <summary>
/// What one app exchanged with one server during a day. Host is the server's name, or its address when no name is known.
/// An empty Host holds the leftovers of an app that talked to very many addresses.
/// A port carries 65536 on top of its number for UDP. First and Last are Unix seconds. Hours has one bit per local hour with traffic.
/// </summary>
public sealed record Seen(string Host, string Ip, int[] Ports, long Down, long Up, long First, long Last, int Hours);

/// <summary>Keeps one small file per day. Use it from one thread.</summary>
public sealed class UsageStore(string dir)
{
    static readonly IReadOnlyDictionary<string, Usage> Nothing = new Dictionary<string, Usage>();
    readonly DayFiles<Dictionary<string, Usage>> files = new(dir, "usage-");

    // A day that has ended never changes, so it is read once.
    readonly Dictionary<DateOnly, IReadOnlyDictionary<string, Usage>> ended = [];

    public IReadOnlyDictionary<string, Usage> Read(DateOnly day, bool hasEnded)
    {
        if (hasEnded && ended.TryGetValue(day, out var known)) return known;
        IReadOnlyDictionary<string, Usage> usage = files.Read(day) ?? Nothing;
        if (hasEnded) ended[day] = usage;
        return usage;
    }

    public void Write(DateOnly day, Dictionary<string, Usage> usage)
    {
        files.Write(day, usage);
        ended.Remove(day);
    }

    /// <summary>Every day that has a file, oldest first.</summary>
    public List<DateOnly> Days() => files.Days();

    public int Delete(Func<DateOnly, bool> which)
    {
        ended.Clear();
        return files.Delete(which);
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
                csv.WriteLine(string.Join(',', day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Cell(u.Name), Cell(u.Path),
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
