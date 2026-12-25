using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using NetTurnstile.Core;

namespace NetTurnstile.Windows;

/// <summary>Reads sent and received byte counts per process from the Windows kernel. Packet contents are never seen.</summary>
public sealed class EtwTrafficSource : ITrafficSource
{
    const string SessionName = "NetTurnstileSession";
    TraceEventSession? session;
    volatile HashSet<IPAddress> local = [];

    public event Action<NetEvent>? Traffic;
    public event Action<IPAddress, string>? NameResolved;
    public event Action<int>? ProcessExited;
    public event Action<string>? Failed;

    public void Start()
    {
        RefreshLocal();
        NetworkChange.NetworkAddressChanged += OnAddressChanged;

        session = new TraceEventSession(SessionName) { StopOnDispose = true };
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.Process);
        session.EnableProvider("Microsoft-Windows-DNS-Client");

        var k = session.Source.Kernel;
        k.TcpIpSend += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, false, false, d.size);
        k.TcpIpRecv += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, false, true, d.size);
        k.TcpIpSendIPV6 += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, false, false, d.size);
        k.TcpIpRecvIPV6 += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, false, true, d.size);
        k.UdpIpSend += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, true, false, d.size);
        k.UdpIpRecv += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, true, true, d.size);
        k.UdpIpSendIPV6 += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, true, false, d.size);
        k.UdpIpRecvIPV6 += d => Emit(d.ProcessID, d.saddr, d.sport, d.daddr, d.dport, true, true, d.size);
        k.ProcessStop += d => ProcessExited?.Invoke(d.ProcessID);

        session.Source.Dynamic.All += d =>
        {
            if ((int)d.ID != 3008 || d.ProviderName != "Microsoft-Windows-DNS-Client") return;
            if (d.PayloadByName("QueryName") is not string host || d.PayloadByName("QueryResults") is not string results) return;
            foreach (var part in results.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (IPAddress.TryParse(part, out var ip)) NameResolved?.Invoke(Normalize(ip), host);
        };

        new Thread(() =>
        {
            try { session.Source.Process(); }
            catch (Exception ex) { Failed?.Invoke(ex.Message); }
        }) { IsBackground = true, Name = "ETW" }.Start();
    }

    void Emit(int pid, IPAddress src, int sport, IPAddress dst, int dport, bool udp, bool down, int size)
    {
        if (size <= 0) return;
        src = Normalize(src); dst = Normalize(dst);
        var mine = local;
        bool srcLocal = IsLocal(src, mine), dstLocal = IsLocal(dst, mine);
        if (srcLocal && dstLocal) return; // traffic that never leaves this PC
        // Which side is remote differs between event types, so decide by our own addresses.
        var useSrc = dstLocal || (!srcLocal && down);
        Traffic?.Invoke(new NetEvent(pid, useSrc ? src : dst, useSrc ? sport : dport, udp, down, size));
    }

    static bool IsLocal(IPAddress ip, HashSet<IPAddress> mine) =>
        IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || mine.Contains(ip);

    static IPAddress Normalize(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && ip.ScopeId != 0
            ? new IPAddress(ip.GetAddressBytes()) : ip;
    }

    void OnAddressChanged(object? s, EventArgs e) => RefreshLocal();

    void RefreshLocal() => local = NetworkInterface.GetAllNetworkInterfaces()
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => Normalize(a.Address)).ToHashSet();

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        session?.Dispose();
    }
}
