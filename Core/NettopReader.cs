using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace NetTurnstile.Core;

/// <summary>
/// Turns what macOS' own nettop prints into network events. nettop is started with -L, which prints a table as CSV over and over:
/// a header, then for each process a line "name.pid" followed by one line per connection, "tcp4 local:port&lt;->remote:port" (or udp4, quic6 and so on).
/// The numbers are totals since a connection was opened, so an event is the difference between two tables.
/// </summary>
public sealed class NettopReader(Action<NetEvent> traffic, Action<int> exited)
{
    /// <summary>For how many tables a connection that is no longer listed is remembered, in case it comes back.</summary>
    const int Memory = 120;

    sealed class Total { public long Down, Up; public int Table; }

    readonly record struct Key(int Pid, bool Udp, IPAddress Remote, int Port, string Local);

    readonly Dictionary<Key, Total> known = [];
    readonly Dictionary<Key, (long Down, long Up)> table = [];
    HashSet<int> pids = [], before = [];
    int nameAt = -1, downAt = -1, upAt = -1, columns, pid = -1, tables;

    /// <summary>Takes one line. A table counts once the header of the next one arrives, or on <see cref="EndTable"/>.</summary>
    public void Read(string line)
    {
        var fields = line.TrimEnd('\r').Split(',');
        if (Array.IndexOf(fields, "bytes_in") is var down and >= 0)
        {
            EndTable();
            (downAt, upAt, columns) = (down, Array.IndexOf(fields, "bytes_out"), fields.Length);
            nameAt = Array.IndexOf(fields, ""); // the column with the names has no heading
            return;
        }
        if (nameAt < 0 || upAt < 0 || fields.Length < columns) return;
        var extra = fields.Length - columns; // a program's name may contain commas itself
        var name = extra == 0 ? fields[nameAt] : string.Join(',', fields[nameAt..(nameAt + extra + 1)]);

        var arrow = name.IndexOf("<->", StringComparison.Ordinal);
        var space = name.IndexOf(' ');
        if (arrow < 0 || space < 0 || space > arrow)
        {
            pid = int.TryParse(name.AsSpan(name.LastIndexOf('.') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;
            if (pid >= 0) pids.Add(pid);
            return;
        }
        if (pid < 0 || !Number(fields[downAt + extra], out var received) || !Number(fields[upAt + extra], out var sent)) return;
        var udp = !name.StartsWith("tcp", StringComparison.Ordinal); // "udp4", and "quic4", which runs over UDP
        var local = name[(space + 1)..arrow];
        if (!Endpoint(name.AsSpan(arrow + 3), out var remote, out var port)) return;
        if (IPAddress.IsLoopback(remote) || (Endpoint(local, out var own, out _) && (IPAddress.IsLoopback(own) || own.Equals(remote) && !own.Equals(IPAddress.Any)))) return; // never leaves this Mac
        if (remote.Equals(IPAddress.Any) && !udp) return; // waiting for a connection
        var key = new Key(pid, udp, remote, port, local);
        // One program can have several sockets that look the same, so they are counted together.
        table.TryGetValue(key, out var sum);
        table[key] = (sum.Down + received, sum.Up + sent);
    }

    /// <summary>Compares the table just read with the one before and reports what changed.</summary>
    public void EndTable()
    {
        if (pids.Count == 0) return;
        var first = tables++ == 0;
        foreach (var (key, now) in table)
        {
            if (!known.TryGetValue(key, out var was))
            {
                known[key] = was = new Total();
                // What was there before the first table was transferred before the app started to count.
                if (first) (was.Down, was.Up) = now;
            }
            // Less than before means that a socket was closed and another one opened in its place; it counts from here on.
            Report(key, true, now.Down - was.Down);
            Report(key, false, now.Up - was.Up);
            (was.Down, was.Up, was.Table) = (now.Down, now.Up, tables);
        }
        table.Clear();
        if (tables % 10 == 0)
            foreach (var (key, total) in known)
                if (tables - total.Table > Memory) known.Remove(key);

        foreach (var gone in before.Except(pids)) exited(gone);
        (before, pids) = (pids, before);
        pids.Clear();
        pid = -1;
    }

    void Report(Key key, bool down, long bytes)
    {
        for (; bytes > 0; bytes -= int.MaxValue)
            traffic(new NetEvent(key.Pid, key.Remote, key.Port, key.Udp, down, (int)Math.Min(bytes, int.MaxValue)));
    }

    static bool Number(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || text == "";

    /// <summary>
    /// Reads "192.0.2.1:443", or "2001:db8::1%en0.443", where the port follows a dot. "*" stands for any address and becomes 0.0.0.0.
    /// </summary>
    static bool Endpoint(ReadOnlySpan<char> text, out IPAddress address, out int port)
    {
        (address, port) = (IPAddress.Any, 0);
        if (text.Length > 1 && text[0] == '*') return true;
        var dot = text.LastIndexOf('.');
        var colon = text.LastIndexOf(':');
        var v6 = text.IndexOf(':') != colon || dot > colon; // an IPv4 address has a single colon, in front of its port
        var at = v6 ? dot : colon;
        if (at <= 0) return false;
        _ = int.TryParse(text[(at + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port); // "*" when there is none
        var host = text[..at];
        if (host.IndexOf('%') is var zone and >= 0) host = host[..zone];
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        address = ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.Equals(IPAddress.IPv6Any) ? IPAddress.Any : ip;
        return true;
    }
}
