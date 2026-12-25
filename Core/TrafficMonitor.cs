using System.Net;
using System.Text.Json;

namespace NetTurnstile.Core;

/// <summary>Turns raw network events into per-app rates, daily totals and connections.</summary>
public sealed class TrafficMonitor(IAppResolver resolver, string dataDir)
{
    const int ChartSeconds = 300;
    static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(5);
    static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(10);

    sealed class Conn
    {
        public required IPAddress Remote; public int Port; public bool Udp;
        public long SecDown, SecUp, RateDown, RateUp, Down, Up; public DateTime Last;
    }
    sealed class App
    {
        public required AppInfo Info;
        public long SecDown, SecUp, RateDown, RateUp, TodayDown, TodayUp;
        public readonly Dictionary<(IPAddress, int, bool), Conn> Conns = [];
    }
    public sealed record Usage(string Name, string Path, long Down, long Up);

    readonly Lock gate = new();
    readonly Dictionary<int, App> byPid = [];
    readonly Dictionary<int, DateTime> exited = [];
    readonly Dictionary<string, App> apps = [];
    readonly Dictionary<IPAddress, string> names = [];
    readonly HashSet<string> known = [];
    readonly Queue<long[]> chart = new();
    DateOnly day = DateOnly.FromDateTime(DateTime.Now);

    /// <summary>Raised once per app, the first time it is ever seen on the network.</summary>
    public event Action<string>? NewApp;

    string KnownFile => Path.Combine(dataDir, "poznate-aplikacije.json");
    string UsageFile(DateOnly d) => Path.Combine(dataDir, $"potrosnja-{d:yyyy-MM-dd}.json");

    public void Load()
    {
        lock (gate)
        {
            if (File.Exists(KnownFile))
                try { known.UnionWith(JsonSerializer.Deserialize<string[]>(File.ReadAllText(KnownFile)) ?? []); }
                catch (JsonException) { File.Delete(KnownFile); }
            var file = UsageFile(day);
            if (!File.Exists(file)) return;
            Dictionary<string, Usage>? saved;
            try { saved = JsonSerializer.Deserialize<Dictionary<string, Usage>>(File.ReadAllText(file)); }
            catch (JsonException) { File.Move(file, file + ".neispravno", true); return; }
            if (saved != null) known.UnionWith(saved.Keys);
            foreach (var (id, u) in saved ?? [])
                apps[id] = new App { Info = new AppInfo(id, u.Name, u.Path, null, null), TodayDown = u.Down, TodayUp = u.Up };
        }
    }

    public void Save()
    {
        string json, knownJson, file;
        lock (gate)
        {
            file = UsageFile(day);
            knownJson = JsonSerializer.Serialize(known);
            json = JsonSerializer.Serialize(apps.Where(a => a.Value.TodayDown + a.Value.TodayUp > 0)
                .ToDictionary(a => a.Key, a => new Usage(a.Value.Info.Name, a.Value.Info.Path, a.Value.TodayDown, a.Value.TodayUp)));
        }
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(file + ".tmp", json);
        File.Move(file + ".tmp", file, true);
        File.WriteAllText(KnownFile, knownJson);
    }

    public void OnTraffic(NetEvent e)
    {
        lock (gate)
        {
            if (!byPid.TryGetValue(e.Pid, out var app))
            {
                var info = resolver.Resolve(e.Pid);
                if (!apps.TryGetValue(info.Id, out app)) apps[info.Id] = app = new App { Info = info };
                app.Info = info; // entries restored from disk have no icon yet
                byPid[e.Pid] = app;
                if (info.Path != "" && known.Add(info.Id)) NewApp?.Invoke(info.Name);
            }
            var key = (e.Remote, e.Port, e.Udp);
            if (!app.Conns.TryGetValue(key, out var c))
                app.Conns[key] = c = new Conn { Remote = e.Remote, Port = e.Port, Udp = e.Udp };
            c.Last = DateTime.UtcNow;
            if (e.Down) { app.SecDown += e.Bytes; app.TodayDown += e.Bytes; c.SecDown += e.Bytes; c.Down += e.Bytes; }
            else { app.SecUp += e.Bytes; app.TodayUp += e.Bytes; c.SecUp += e.Bytes; c.Up += e.Bytes; }
        }
    }

    public void OnName(IPAddress ip, string host)
    {
        lock (gate) { if (names.Count > 20000) names.Clear(); names[ip] = host; }
    }

    public void OnExit(int pid)
    {
        lock (gate) if (byPid.ContainsKey(pid)) exited[pid] = DateTime.UtcNow;
    }

    /// <summary>Call once a second.</summary>
    public void Tick()
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            long down = 0, up = 0;
            foreach (var a in apps.Values)
            {
                (a.RateDown, a.RateUp, a.SecDown, a.SecUp) = (a.SecDown, a.SecUp, 0, 0);
                down += a.RateDown; up += a.RateUp;
                foreach (var (k, c) in a.Conns)
                {
                    (c.RateDown, c.RateUp, c.SecDown, c.SecUp) = (c.SecDown, c.SecUp, 0, 0);
                    if (now - c.Last > ConnectionLifetime) a.Conns.Remove(k);
                }
            }
            chart.Enqueue([DateTimeOffset.UtcNow.ToUnixTimeSeconds(), down, up]);
            while (chart.Count > ChartSeconds) chart.Dequeue();

            // Process ids get reused, so forget them shortly after the process ends.
            foreach (var (pid, at) in exited)
                if (now - at > ExitGrace) { exited.Remove(pid); byPid.Remove(pid); }
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (today == day) return;
        Save();
        lock (gate)
        {
            day = today;
            foreach (var a in apps.Values) a.TodayDown = a.TodayUp = 0;
        }
    }

    public AppInfo? Find(string id) { lock (gate) return apps.GetValueOrDefault(id)?.Info; }

    /// <summary>Icons are sent only once per app; expandedId selects whose connections to include.</summary>
    public object Snapshot(string? expandedId, HashSet<string> iconsSent, bool fullChart)
    {
        lock (gate)
        {
            var list = apps.Values.Where(a => a.TodayDown + a.TodayUp > 0 || a.Conns.Count > 0).Select(a => new
            {
                id = a.Info.Id, name = a.Info.Name, path = a.Info.Path, locked = a.Info.Protected,
                icon = a.Info.Icon != null && iconsSent.Add(a.Info.Id) ? a.Info.Icon : null,
                down = a.RateDown, up = a.RateUp, todayDown = a.TodayDown, todayUp = a.TodayUp, conns = a.Conns.Count
            }).ToList();
            var conns = expandedId != null && apps.TryGetValue(expandedId, out var x)
                ? x.Conns.Values.OrderByDescending(c => c.Down + c.Up).Take(100).Select(c => new
                {
                    ip = c.Remote.ToString(), host = names.GetValueOrDefault(c.Remote), port = c.Port,
                    proto = c.Udp ? "UDP" : "TCP", down = c.RateDown, up = c.RateUp, total = c.Down + c.Up
                }).ToList() : null;
            return new { type = "data", apps = list, expanded = expandedId, conns, chart = fullChart ? chart.ToArray() : chart.TakeLast(1).ToArray(), full = fullChart };
        }
    }
}
