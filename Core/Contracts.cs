using System.Net;

namespace NetTurnstile.Core;

// Everything platform specific sits behind these interfaces, so a macOS version
// only has to supply its own implementations.

public readonly record struct NetEvent(int Pid, IPAddress Remote, int Port, bool Udp, bool Down, int Bytes);

public sealed record AppInfo(string Id, string Name, string Path, string? Icon, string? Protected);

public sealed record BlockRule(string Id, string Kind, string Name, string Value);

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
    void BlockApp(string path, string name);
    void BlockAddress(string address);
    void Unblock(string id);
}
