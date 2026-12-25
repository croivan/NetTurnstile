using System.Net;

namespace NetTurnstile.Core;

// Everything platform specific sits behind these interfaces, so a macOS version
// only has to supply its own implementations.

public readonly record struct NetEvent(int Pid, IPAddress Remote, int Port, bool Udp, bool Down, int Bytes);

public sealed record AppInfo(string Id, string Name, string Path, string? Icon, string? Protected);

/// <summary>Kind is "app", "ip" or "country". Until is set for a block that ends by itself.</summary>
public sealed record BlockRule(string Id, string Kind, string Name, string Value, DateTimeOffset? Until = null);

public interface ITrafficSource : IDisposable
{
    event Action<NetEvent>? Traffic;
    event Action<IPAddress, string>? NameResolved;
    event Action<int>? ProcessExited;
    event Action<string>? Failed;
    void Start();
}

public interface IAppResolver
{
    AppInfo Resolve(int pid);
    AppInfo FromSaved(string id, string name, string path);
}

public interface IBlocker
{
    IReadOnlyList<BlockRule> List();
    void BlockApp(string path, string name, DateTimeOffset? until);
    void BlockAddress(string address, DateTimeOffset? until);

    /// <summary>Returns how many addresses were left reachable because this PC needs them.</summary>
    int BlockCountry(string code, string name, IReadOnlyList<AddressRange> ranges, DateTimeOffset? until);
    void Unblock(string id);

    /// <summary>Removes the blocks whose time is up and returns them.</summary>
    IReadOnlyList<BlockRule> RemoveExpired(DateTimeOffset now);
}
