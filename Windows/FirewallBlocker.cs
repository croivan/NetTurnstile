using System.Net;
using System.Net.NetworkInformation;
using NetTurnstile.Core;

namespace NetTurnstile.Windows;

/// <summary>Blocks through Windows Firewall. Only ever touches rules in its own group.</summary>
public sealed class FirewallBlocker : IBlocker
{
    // Windows Firewall rejects '|' in rule text; '>' is safe because paths cannot contain it.
    const string Group = "NetTurnstile";
    const int Inbound = 1, Outbound = 2, ActionBlock = 0, AllProfiles = int.MaxValue;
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
            var name = ((string)r.Name).Split('-');            // NetTurnstile-id-out
            var desc = ((string?)r.Description ?? "").Split('>', 3); // kind>value>name
            if (name.Length == 3 && desc.Length == 3) found[name[1]] = new BlockRule(name[1], desc[0], desc[2], desc[1]);
        }
        return found.Values.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public void BlockApp(string path, string name)
    {
        if (!File.Exists(path)) throw new InvalidOperationException("The program is no longer at that location.");
        if (WindowsAppResolver.ProtectedReason(path) is { } why) throw new InvalidOperationException(why);
        Add("app", path, name, r => r.ApplicationName = path);
    }

    public void BlockAddress(string address)
    {
        address = address.Trim();
        if (!address.Contains('/') && IPAddress.TryParse(address, out var one)) address = $"{one}/{(one.GetAddressBytes().Length * 8)}";
        if (!IPNetwork.TryParse(address, out var net)) throw new InvalidOperationException("Enter a valid IP address, such as 203.0.113.5 or 203.0.113.0/24.");
        var v4 = net.BaseAddress.GetAddressBytes().Length == 4;
        if (net.PrefixLength < (v4 ? 8 : 16)) throw new InvalidOperationException("That range is too wide. It would block a large part of the internet.");
        foreach (var ip in Essential())
            if (net.Contains(ip)) throw new InvalidOperationException($"That includes {ip} (this PC, your router or DNS), so you would lose your connection.");
        var single = net.PrefixLength == (v4 ? 32 : 128);
        var value = single ? net.BaseAddress.ToString() : net.ToString();
        Add("ip", value, value, r => r.RemoteAddresses = value);
    }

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

    void Add(string kind, string value, string name, Action<dynamic> target)
    {
        lock (gate)
        {
            if (List().Any(r => r.Kind == kind && r.Value.Equals(value, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("That is already blocked.");
            var id = Guid.NewGuid().ToString("N")[..12];
            dynamic policy = Create("HNetCfg.FwPolicy2");
            try
            {
                foreach (var (dir, tag) in new[] { (Outbound, "out"), (Inbound, "in") })
                {
                    dynamic r = Create("HNetCfg.FWRule");
                    r.Name = $"{Group}-{id}-{tag}";
                    r.Description = $"{kind}>{value}>{name.Replace('|', ' ')}";
                    r.Grouping = Group;
                    r.Direction = dir;
                    r.Action = ActionBlock;
                    r.Profiles = AllProfiles;
                    target(r);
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

    static void Remove(dynamic policy, string id)
    {
        foreach (var tag in new[] { "out", "in" })
            try { policy.Rules.Remove($"{Group}-{id}-{tag}"); } catch (FileNotFoundException) { }
    }
}

static class IpExtensions
{
    public static long ScopeId(this IPAddress ip) =>
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? ip.ScopeId : 0;
}


