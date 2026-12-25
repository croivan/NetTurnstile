using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NetTurnstile.Core;

/// <summary>A run of neighbouring addresses. IPv4 addresses are kept as their 32-bit value.</summary>
public readonly record struct AddressRange(UInt128 First, UInt128 Last, bool V6)
{
    public static (UInt128 Value, bool V6) Number(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        Span<byte> bytes = stackalloc byte[16];
        ip.TryWriteBytes(bytes, out var length);
        return length == 4 ? (BinaryPrimitives.ReadUInt32BigEndian(bytes), false) : (BinaryPrimitives.ReadUInt128BigEndian(bytes), true);
    }

    static string Text(UInt128 value, bool v6)
    {
        Span<byte> bytes = stackalloc byte[16];
        if (v6) BinaryPrimitives.WriteUInt128BigEndian(bytes, value); else BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return new IPAddress(bytes[..(v6 ? 16 : 4)]).ToString();
    }

    /// <summary>One address, or "first-last", the way firewalls write a range.</summary>
    public override string ToString() => First == Last ? Text(First, V6) : $"{Text(First, V6)}-{Text(Last, V6)}";

    /// <summary>The same ranges with single addresses cut out of them.</summary>
    public static List<AddressRange> Without(IEnumerable<AddressRange> ranges, IEnumerable<IPAddress> keep, out int cut)
    {
        var list = ranges.ToList();
        cut = 0;
        foreach (var ip in keep.Distinct())
        {
            var (n, v6) = Number(ip);
            var i = list.FindIndex(r => r.V6 == v6 && r.First <= n && n <= r.Last);
            if (i < 0) continue;
            cut++;
            var r = list[i];
            list.RemoveAt(i);
            if (n < r.Last) list.Insert(i, r with { First = n + 1 });
            if (n > r.First) list.Insert(i, r with { Last = n - 1 });
        }
        return list;
    }
}

/// <summary>
/// Tells which country an address is in. The file is a gzip of "# yyyy-MM-dd" followed by
/// lines of "first address,last address,country code".
/// </summary>
public sealed class CountryData
{
    public const string FileName = "countries.csv.gz";

    /// <summary>Returned for addresses that belong to no country: this PC, the local network, multicast.</summary>
    public const string Local = "local";

    readonly uint[] first4, last4;
    readonly UInt128[] first6, last6;
    readonly string[] code4, code6;

    /// <summary>The day the list was downloaded.</summary>
    public DateOnly Date { get; }
    public int Countries { get; }
    public int Ranges => first4.Length + first6.Length;

    CountryData(DateOnly date, List<(UInt128 First, UInt128 Last, string Code)> v4, List<(UInt128 First, UInt128 Last, string Code)> v6)
    {
        Date = date;
        v4.Sort((a, b) => a.First.CompareTo(b.First));
        v6.Sort((a, b) => a.First.CompareTo(b.First));
        (first4, last4, code4) = (v4.Select(r => (uint)r.First).ToArray(), v4.Select(r => (uint)r.Last).ToArray(), v4.Select(r => r.Code).ToArray());
        (first6, last6, code6) = (v6.Select(r => r.First).ToArray(), v6.Select(r => r.Last).ToArray(), v6.Select(r => r.Code).ToArray());
        Countries = code4.Concat(code6).Distinct().Count();
    }

    public static CountryData Read(Stream file)
    {
        using var text = new StreamReader(new GZipStream(file, CompressionMode.Decompress), Encoding.ASCII);
        if (text.ReadLine() is not ['#', ' ', .. var day] || !DateOnly.TryParseExact(day, "yyyy-MM-dd", out var date))
            throw new InvalidDataException("This is not a country file.");
        var codes = new Dictionary<string, string>(); // one string per country instead of one per line
        var v4 = new List<(UInt128, UInt128, string)>(320_000);
        var v6 = new List<(UInt128, UInt128, string)>(320_000);
        while (text.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            int a = line.IndexOf(','), b = line.LastIndexOf(',');
            if (a < 1 || b <= a || line.Length - b != 3 || !IPAddress.TryParse(line.AsSpan(0, a), out var from) || !IPAddress.TryParse(line.AsSpan(a + 1, b - a - 1), out var to))
                throw new InvalidDataException("The country file is damaged.");
            var (first, v6First) = AddressRange.Number(from);
            var (last, v6Last) = AddressRange.Number(to);
            if (v6First != v6Last || last < first) throw new InvalidDataException("The country file is damaged.");
            var code = line[(b + 1)..];
            if (!codes.TryGetValue(code, out var shared)) codes[code] = shared = code;
            (v6First ? v6 : v4).Add((first, last, shared));
        }
        return new CountryData(date, v4, v6);
    }

    /// <summary>The newest readable file among the given ones, or null when there is none.</summary>
    public static CountryData? Load(params string[] files)
    {
        CountryData? best = null;
        foreach (var file in files)
        {
            try
            {
                using var stream = File.OpenRead(file);
                var data = Read(stream);
                if (best is null || data.Date > best.Date) best = data;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { } // the other copy still works
        }
        return best;
    }

    /// <summary>A two-letter country code, <see cref="Local"/>, or null when the address is not in the list.</summary>
    public string? Find(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IsLocal(ip)) return Local;
        var (n, v6) = AddressRange.Number(ip);
        if (v6)
        {
            var i = Array.BinarySearch(first6, n);
            if (i < 0) i = ~i - 1;
            return i >= 0 && n <= last6[i] ? code6[i] : null;
        }
        else
        {
            var i = Array.BinarySearch(first4, (uint)n);
            if (i < 0) i = ~i - 1;
            return i >= 0 && (uint)n <= last4[i] ? code4[i] : null;
        }
    }

    public List<AddressRange> RangesOf(string code)
    {
        var list = new List<AddressRange>();
        for (var i = 0; i < first4.Length; i++) if (code4[i] == code) list.Add(new(first4[i], last4[i], false));
        for (var i = 0; i < first6.Length; i++) if (code6[i] == code) list.Add(new(first6[i], last6[i], true));
        return list;
    }

    static bool IsLocal(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any);
        Span<byte> b = stackalloc byte[4];
        ip.TryWriteBytes(b, out _);
        return b[0] is 0 or 10 or 127 || b[0] >= 224                 // this network, private, loopback, multicast and reserved
            || b[0] == 172 && b[1] is >= 16 and <= 31                // private
            || b[0] == 192 && b[1] == 168                            // private
            || b[0] == 169 && b[1] == 254                            // link-local
            || b[0] == 100 && b[1] is >= 64 and <= 127;              // shared by providers, not tied to a country
    }

    const string Source = "https://github.com/sapics/ip-location-db/releases/download/";
    static readonly string[] Lists = ["server-country-ipv4.csv", "server-country-ipv6.csv"];

    /// <summary>Downloads the current lists, checks them and saves them as <paramref name="file"/>.</summary>
    public static async Task<CountryData> DownloadAsync(string file)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetTurnstile");
        var parts = new List<byte[]>();
        foreach (var list in Lists)
        {
            var bytes = await http.GetByteArrayAsync($"{Source}latest/{list}");
            var published = await http.GetStringAsync($"{Source}checksum/{list}.sha256");
            if (!published.StartsWith(Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download was damaged on the way. Try again.");
            parts.Add(bytes);
        }
        var temp = file + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using (var packed = new GZipStream(File.Create(temp), CompressionLevel.Optimal))
        {
            packed.Write(Encoding.ASCII.GetBytes($"# {DateTime.UtcNow:yyyy-MM-dd}\n"));
            foreach (var part in parts) { packed.Write(part); packed.WriteByte((byte)'\n'); }
        }
        CountryData data;
        using (var check = File.OpenRead(temp)) data = Read(check);
        if (data.Countries < 150 || data.Ranges < 100_000) throw new InvalidDataException("The downloaded country list looks incomplete. Try again later.");
        File.Move(temp, file, true);
        return data;
    }
}
