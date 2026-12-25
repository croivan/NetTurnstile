using System.Net;
using System.Net.NetworkInformation;
using NetTurnstile.Core;

namespace NetTurnstile.Windows;

/// <summary>Blocks through Windows Firewall. Only ever touches rules in its own group.</summary>
public sealed class FirewallBlocker : IBlocker
{
    // A block is one outbound and one inbound rule named "NetTurnstile-<id>-out" and "-in". Their description
    // is "kind>value>name", or "kind@<unix seconds>>value>name" when the block ends by itself.
    // Windows Firewall rejects '|' in rule text; '>' is safe because paths cannot contain it.
    const string Group = "NetTurnstile";
    const int Inbound = 1, Outbound = 2, ActionBlock = 0, AllProfiles = int.MaxValue;

    /// <summary>Windows refuses a rule with much more than 10,000 addresses, so a country is spread over several.</summary>
    const int AddressesPerRule = 5000;

    /// <summary>The end of the year 9999, the last second a date can hold.</summary>
    const long LastSecond = 253402300799;

    readonly Lock gate = new();
    List<BlockRule>? cache;

    static dynamic Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;

    public IReadOnlyList<BlockRule> List()
    {
        lock (gate) return cache ??= Read();
    }

    static List<BlockRule> Read()
    {
        var found = new Dictionary<string, BlockRule>();
        dynamic policy = Create("HNetCfg.FwPolicy2");
        foreach (dynamic r in policy.Rules)
        {
            if ((string?)r.Grouping != Group) continue;
            if (Parse((string)r.Name, (string?)r.Description) is { } rule) found[rule.Id] = rule;
        }
        return found.Values.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The block a firewall rule belongs to, or null when its name or description is not in this app's form.</summary>
    public static BlockRule? Parse(string ruleName, string? description)
    {
        var name = ruleName.Split('-');
        var desc = (description ?? "").Split('>', 3);
        if (name.Length != 3 || desc.Length != 3) return null;
        var kind = desc[0].Split('@');
        // A time that no calendar holds, in a rule somebody edited, counts as no end time.
        DateTimeOffset? until = kind.Length == 2 && long.TryParse(kind[1], out var seconds) && seconds is >= 0 and <= LastSecond ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        return new BlockRule(name[1], kind[0], desc[2], desc[1], until);
    }

    /// <summary>The description that <see cref="Parse"/> reads back.</summary>
    public static string Describe(string kind, string value, string name, DateTimeOffset? until) =>
        $"{(until is { } end ? $"{kind}@{end.ToUnixTimeSeconds()}" : kind)}>{value}>{name.Replace('|', ' ')}";

    public void BlockApp(string path, string name, DateTimeOffset? until)
    {
        if (!File.Exists(path)) throw new InvalidOperationException("The program is no longer at that location.");
        if (WindowsAppResolver.ProtectedReason(path) is { } why) throw new InvalidOperationException(why);
        Add("app", path, name, until, r => r.ApplicationName = path);
    }

    public void BlockAddress(string address, DateTimeOffset? until)
    {
        var value = CheckAddress(address, Essential());
        Add("ip", value, value, until, r => r.RemoteAddresses = value);
    }

    /// <summary>
    /// The address or range the way the firewall takes it. Refuses what is not an address, what would block
    /// a large part of the internet, and what contains one of the <paramref name="essential"/> addresses.
    /// </summary>
    public static string CheckAddress(string address, IEnumerable<IPAddress> essential)
    {
        address = address.Trim();
        var slash = address.IndexOf('/');
        var start = slash < 0 ? address : address[..slash];
        // "203.0.113" and "010.0.0.1" also read as addresses, only not as the ones they look like: 203.0.0.113 and 8.0.0.1.
        var plain = IPAddress.TryParse(start, out var one) && (one.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || one.ToString() == start);
        if (plain && slash < 0) address = $"{one}/{(one!.GetAddressBytes().Length * 8)}";
        if (!plain || !IPNetwork.TryParse(address, out var net)) throw new InvalidOperationException("Enter a valid IP address, such as 203.0.113.5 or 203.0.113.0/24.");
        var v4 = net.BaseAddress.GetAddressBytes().Length == 4;
        if (net.PrefixLength < (v4 ? 8 : 16)) throw new InvalidOperationException("That range is too wide. It would block a large part of the internet.");
        foreach (var ip in essential)
            if (net.Contains(ip)) throw new InvalidOperationException($"That includes {ip} (this PC, your router or DNS), so you would lose your connection.");
        var single = net.PrefixLength == (v4 ? 32 : 128);
        return single ? net.BaseAddress.ToString() : net.ToString();
    }

    public int BlockCountry(string code, string name, IReadOnlyList<AddressRange> ranges, DateTimeOffset? until)
    {
        // A public DNS server may sit in the country being blocked; without it nothing would resolve any more.
        var open = AddressRange.Without(ranges, Essential(), out var kept);
        if (open.Count == 0) throw new InvalidOperationException("No addresses are known for that country.");
        var parts = open.Chunk(AddressesPerRule).Select(chunk => string.Join(',', chunk)).Select(list => (Action<dynamic>)(r => r.RemoteAddresses = list));
        Add("country", code, name, until, parts.ToArray());
        return kept;
    }

    /// <summary>Addresses that must stay reachable: this PC's own, its routers and its DNS servers.</summary>
    static IEnumerable<IPAddress> Essential()
    {
        yield return IPAddress.Loopback; yield return IPAddress.IPv6Loopback;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            var p = n.GetIPProperties();
            foreach (var ip in p.UnicastAddresses.Select(a => a.Address).Concat(p.GatewayAddresses.Select(g => g.Address)).Concat(p.DnsAddresses))
                yield return ip.ScopeId() == 0 ? ip : new IPAddress(ip.GetAddressBytes());
        }
    }

    /// <summary>Each target fills in one outbound and one inbound rule.</summary>
    void Add(string kind, string value, string name, DateTimeOffset? until, params Action<dynamic>[] targets)
    {
        lock (gate)
        {
            if (List().Any(r => r.Kind == kind && r.Value.Equals(value, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("That is already blocked.");
            var id = Guid.NewGuid().ToString("N")[..12];
            dynamic policy = Create("HNetCfg.FwPolicy2");
            try
            {
                for (var part = 0; part < targets.Length; part++)
                    foreach (var (dir, tag) in new[] { (Outbound, "out"), (Inbound, "in") })
                    {
                        dynamic r = Create("HNetCfg.FWRule");
                        r.Name = $"{Group}-{id}-{tag}{(part > 0 ? part + 1 : "")}";
                        r.Description = Describe(kind, value, name, until);
                        r.Grouping = Group;
                        r.Direction = dir;
                        r.Action = ActionBlock;
                        r.Profiles = AllProfiles;
                        targets[part](r);
                        r.Enabled = true;
                        policy.Rules.Add(r);
                    }
            }
            catch { Remove(policy, id); throw; }
            finally { cache = null; }
        }
    }

    public void Unblock(string id)
    {
        lock (gate)
        {
            if (List().All(r => r.Id != id)) throw new InvalidOperationException("That rule no longer exists.");
            Remove(Create("HNetCfg.FwPolicy2"), id);
            cache = null;
        }
    }

    public IReadOnlyList<BlockRule> RemoveExpired(DateTimeOffset now)
    {
        lock (gate)
        {
            var due = List().Where(r => r.Until <= now).ToList();
            if (due.Count == 0) return due;
            dynamic policy = Create("HNetCfg.FwPolicy2");
            foreach (var rule in due) Remove(policy, rule.Id);
            cache = null;
            return due;
        }
    }

    /// <summary>Removes every rule of one block, however many it was spread over.</summary>
    static void Remove(dynamic policy, string id)
    {
        var prefix = $"{Group}-{id}-";
        var names = new List<string>();
        foreach (dynamic r in policy.Rules)
            if ((string?)r.Grouping == Group && ((string)r.Name).StartsWith(prefix, StringComparison.Ordinal)) names.Add((string)r.Name);
        foreach (var name in names)
            try { policy.Rules.Remove(name); } catch (FileNotFoundException) { }
    }
}

static class IpExtensions
{
    public static long ScopeId(this IPAddress ip) =>
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? ip.ScopeId : 0;
}
