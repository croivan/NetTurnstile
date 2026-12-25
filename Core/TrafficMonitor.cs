using System.Net;
using System.Text.Json;

namespace NetTurnstile.Core;

/// <summary>Turns raw network events into per-app rates, daily totals and connections.</summary>
public sealed class TrafficMonitor(IAppResolver resolver, UsageStore store, string dataDir, TimeProvider clock)
{
    const int ChartSeconds = 3600;
    static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(5);
    static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(10);

    // An app that talks to thousands of addresses, like file sharing, keeps only its largest servers by name.
    const int MaxServers = 600, ServersAfterFolding = 400, MaxPorts = 4;
    const int UdpFlag = 0x10000;

    sealed class Conn
    {
        public required IPAddress Remote; public int Port; public bool Udp;
        public long SecDown, SecUp, RateDown, RateUp, Down, Up; public DateTime Last;
        public Server? Server;
    }
    /// <summary>Today's entry in the connection history: everything one app exchanged with one server.</summary>
    sealed class Server
    {
        public required string Host; public IPAddress? Ip; public readonly List<int> Ports = [];
        public long Down, Up, First, Last; public int Hours;
        public bool Dropped; // no longer in the app's list; a connection that still points here looks its server up again
        public Seen ToSeen() => new(Host, Ip?.ToString() ?? "", [.. Ports], Down, Up, First, Last, Hours);
    }
    sealed class App
    {
        public required AppInfo Info;
        public long SecDown, SecUp, RateDown, RateUp, TodayDown, TodayUp;
        public readonly Dictionary<(IPAddress, int, bool), Conn> Conns = [];
        public readonly Dictionary<string, Server> Servers = new(StringComparer.OrdinalIgnoreCase);
    }

    readonly DayFiles<Dictionary<string, Seen[]>> connFiles = new(dataDir, "conns-");
    long nowSeconds = clock.GetUtcNow().ToUnixTimeSeconds();
    int hourBit = 1 << clock.GetLocalNow().Hour;
    bool keepConnections;
    readonly Lock gate = new();
    readonly Dictionary<int, App> byPid = [];
    readonly Dictionary<int, DateTime> exited = [];
    readonly Dictionary<string, App> apps = [];
    readonly Dictionary<IPAddress, string> names = [];
    readonly HashSet<string> known = [];
    readonly Queue<long[]> chart = new();
    DateOnly day = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
    long nowDown, nowUp;

    /// <summary>Tells which country an address is in. Stays unset until country data is available.</summary>
    public Func<IPAddress, string?>? Locate { get; set; }

    /// <summary>Raised once per app, the first time it is ever seen on the network.</summary>
    public event Action<string>? NewApp;

    string KnownFile => Path.Combine(dataDir, "known-apps.json");

    /// <summary>Bytes per second, down and up, during the last full second.</summary>
    public (long Down, long Up) Speed { get { lock (gate) return (nowDown, nowUp); } }

    public void Load()
    {
        lock (gate)
        {
            if (File.Exists(KnownFile))
                try { known.UnionWith(JsonSerializer.Deserialize<string[]>(File.ReadAllText(KnownFile)) ?? []); }
                catch (JsonException) { File.Delete(KnownFile); }
            foreach (var (id, u) in store.Read(day, false))
            {
                known.Add(id);
                apps[id] = new App { Info = resolver.FromSaved(id, u.Name, u.Path), TodayDown = u.Down, TodayUp = u.Up };
            }
            if (keepConnections) LoadConnections();
        }
    }

    public void Save()
    {
        DateOnly date; Dictionary<string, Usage> usage; string knownJson;
        lock (gate) { date = day; usage = Today(); knownJson = JsonSerializer.Serialize(known); }
        store.Write(date, usage);
        File.WriteAllText(KnownFile, knownJson);
    }

    /// <summary>
    /// Whether to remember which servers each app talks to. Off until the window says otherwise,
    /// so the modes without a window never write that history.
    /// </summary>
    public bool KeepConnections
    {
        get { lock (gate) return keepConnections; }
        set { lock (gate) { if (value && !keepConnections && apps.Count > 0) LoadConnections(); keepConnections = value; } }
    }

    /// <summary>The saved servers of one day. What an edited file left incomplete is filled in or dropped.</summary>
    Dictionary<string, Seen[]> ReadConnections(DateOnly date)
    {
        var log = connFiles.Read(date);
        if (log == null) return [];
        foreach (var (id, list) in log.ToList())
            log[id] = [.. (list ?? []).Where(s => s?.Host != null).Select(s => s with { Ip = s.Ip ?? "", Ports = s.Ports ?? [] })];
        return log;
    }

    /// <summary>Picks up what was saved earlier today. Call with the lock held.</summary>
    void LoadConnections()
    {
        foreach (var (id, list) in ReadConnections(day))
        {
            if (!apps.TryGetValue(id, out var app) || app.Servers.Count > 0) continue;
            foreach (var s in list)
            {
                var server = app.Servers[s.Host] = new Server { Host = s.Host, Ip = IPAddress.TryParse(s.Ip, out var ip) ? ip : null, Down = s.Down, Up = s.Up, First = s.First, Last = s.Last, Hours = s.Hours };
                server.Ports.AddRange(s.Ports.Take(MaxPorts));
                // Windows won't look a name up again while it remembers the answer, so this is the only way to still know it.
                if (server.Ip != null && s.Host != s.Ip) names.TryAdd(server.Ip, s.Host);
            }
        }
    }

    /// <summary>Written less often than the totals: it is larger, and a few lost minutes of it matter less.</summary>
    public void SaveConnections()
    {
        DateOnly date; Dictionary<string, Seen[]> log;
        lock (gate)
        {
            if (!keepConnections) return;
            date = day;
            log = apps.Where(a => a.Value.Servers.Count > 0).ToDictionary(a => a.Key, a => a.Value.Servers.Values.Select(s => s.ToSeen()).ToArray());
        }
        if (log.Count == 0) return;
        try { connFiles.Write(date, log); }
        catch (IOException) { } // something is reading the file right now; the next round writes it
    }

    /// <summary>The entry a connection adds to, made on first use. Call with the lock held.</summary>
    Server ServerFor(App app, NetEvent e)
    {
        var host = names.GetValueOrDefault(e.Remote) ?? e.Remote.ToString();
        if (!app.Servers.TryGetValue(host, out var server))
        {
            if (app.Servers.Count >= MaxServers) Fold(app);
            app.Servers[host] = server = new Server { Host = host, First = nowSeconds };
        }
        server.Ip = e.Remote;
        var port = e.Port | (e.Udp ? UdpFlag : 0);
        if (server.Ports.Count < MaxPorts && !server.Ports.Contains(port)) server.Ports.Add(port);
        return server;
    }

    /// <summary>Moves the smallest servers of an app into one nameless entry. Call with the lock held.</summary>
    static void Fold(App app)
    {
        if (!app.Servers.TryGetValue("", out var rest)) app.Servers[""] = rest = new Server { Host = "", First = long.MaxValue };
        foreach (var s in app.Servers.Values.Where(s => s != rest).OrderBy(s => s.Down + s.Up).Take(app.Servers.Count - ServersAfterFolding).ToList())
        {
            app.Servers.Remove(s.Host);
            s.Dropped = true;
            rest.Down += s.Down; rest.Up += s.Up; rest.Hours |= s.Hours;
            rest.First = Math.Min(rest.First, s.First); rest.Last = Math.Max(rest.Last, s.Last);
        }
    }

    /// <summary>Forgets today's servers in memory. Call with the lock held.</summary>
    void DropServers()
    {
        foreach (var a in apps.Values)
        {
            foreach (var s in a.Servers.Values) s.Dropped = true;
            a.Servers.Clear();
        }
    }

    /// <summary>
    /// The servers an app talked to during <paramref name="days"/> days, the newest of them <paramref name="skip"/> days ago.
    /// Reads one file per day, so call it off the window's thread.
    /// </summary>
    public IReadOnlyList<Seen> Connections(string appId, int skip, int days)
    {
        DateOnly today; Seen[] live;
        lock (gate)
        {
            if (!keepConnections) return [];
            today = day;
            live = apps.TryGetValue(appId, out var app) ? [.. app.Servers.Values.Select(s => s.ToSeen())] : [];
        }
        var sum = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        for (var d = today.AddDays(1 - skip - days); d <= today.AddDays(-skip); d = d.AddDays(1)) // oldest first, so the newest address wins
        {
            Seen[] list;
            try { list = d == today ? live : ReadConnections(d).GetValueOrDefault(appId) ?? []; }
            catch (IOException) { continue; } // the day is being deleted or written right now
            foreach (var s in list)
                sum[s.Host] = !sum.TryGetValue(s.Host, out var t) ? s : s with
                {
                    Down = t.Down + s.Down, Up = t.Up + s.Up, First = Math.Min(t.First, s.First), Last = Math.Max(t.Last, s.Last),
                    Hours = t.Hours | s.Hours, Ports = [.. s.Ports.Union(t.Ports).Take(MaxPorts)],
                };
        }
        return [.. sum.Values];
    }

    /// <summary>Deletes the saved connection history, today included.</summary>
    public void ClearConnections()
    {
        lock (gate) DropServers();
        connFiles.Delete(_ => true);
    }

    /// <summary>Call with the lock held.</summary>
    Dictionary<string, Usage> Today() => apps.Where(a => a.Value.TodayDown + a.Value.TodayUp > 0)
        .ToDictionary(a => a.Key, a => new Usage(a.Value.Info.Name, a.Value.Info.Path, a.Value.TodayDown, a.Value.TodayUp));

    public void OnTraffic(NetEvent e)
    {
        lock (gate)
        {
            if (!byPid.TryGetValue(e.Pid, out var app))
            {
                var info = resolver.Resolve(e.Pid);
                if (!apps.TryGetValue(info.Id, out app)) apps[info.Id] = app = new App { Info = info };
                app.Info = info;
                byPid[e.Pid] = app;
                if (info.Path != "" && known.Add(info.Id)) NewApp?.Invoke(info.Name);
            }
            var key = (e.Remote, e.Port, e.Udp);
            if (!app.Conns.TryGetValue(key, out var c))
                app.Conns[key] = c = new Conn { Remote = e.Remote, Port = e.Port, Udp = e.Udp };
            c.Last = clock.GetUtcNow().UtcDateTime;
            if (e.Down) { app.SecDown += e.Bytes; app.TodayDown += e.Bytes; c.SecDown += e.Bytes; c.Down += e.Bytes; }
            else { app.SecUp += e.Bytes; app.TodayUp += e.Bytes; c.SecUp += e.Bytes; c.Up += e.Bytes; }
            if (!keepConnections) return;
            var server = c.Server is { Dropped: false } ? c.Server : c.Server = ServerFor(app, e);
            if (e.Down) server.Down += e.Bytes; else server.Up += e.Bytes;
            server.Last = nowSeconds;
            server.Hours |= hourBit;
        }
    }

    public void OnName(IPAddress ip, string host)
    {
        lock (gate) { if (names.Count > 20000) names.Clear(); names[ip] = host; }
    }

    public void OnExit(int pid)
    {
        lock (gate) if (byPid.ContainsKey(pid)) exited[pid] = clock.GetUtcNow().UtcDateTime;
    }

    /// <summary>Call once a second.</summary>
    public void Tick()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            nowSeconds = new DateTimeOffset(now).ToUnixTimeSeconds();
            hourBit = 1 << clock.GetLocalNow().Hour;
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
            (nowDown, nowUp) = (down, up);
            chart.Enqueue([nowSeconds, down, up]);
            while (chart.Count > ChartSeconds) chart.Dequeue();

            // Process ids get reused, so forget them shortly after the process ends.
            foreach (var (pid, at) in exited)
                if (now - at > ExitGrace) { exited.Remove(pid); byPid.Remove(pid); }
        }
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        if (today == day) return;
        Save();
        SaveConnections();
        lock (gate)
        {
            day = today;
            foreach (var a in apps.Values) a.TodayDown = a.TodayUp = 0;
            DropServers();
        }
    }

    public AppInfo? Find(string id) { lock (gate) return apps.GetValueOrDefault(id)?.Info; }

    /// <summary>Totals for the last <paramref name="days"/> days, today included.</summary>
    public UsageReport History(int days)
    {
        DateOnly today; IReadOnlyDictionary<string, Usage> live;
        lock (gate) { today = day; live = Today(); }
        var list = new List<DayTotal>();
        var total = new Dictionary<string, Usage>();
        for (var d = today.AddDays(1 - days); d <= today; d = d.AddDays(1))
        {
            var usage = d == today ? live : store.Read(d, true);
            list.Add(new DayTotal(d, usage.Values.Sum(u => u.Down), usage.Values.Sum(u => u.Up)));
            foreach (var (id, u) in usage) // the newest name wins, an update may have renamed the app
                total[id] = total.TryGetValue(id, out var sum) ? u with { Down = sum.Down + u.Down, Up = sum.Up + u.Up } : u;
        }
        return new UsageReport(list, total);
    }

    public (long Down, long Up) MonthTotal()
    {
        int dayOfMonth;
        lock (gate) dayOfMonth = day.Day;
        var days = History(dayOfMonth).Days;
        return (days.Sum(d => d.Down), days.Sum(d => d.Up));
    }

    /// <summary>Writes every saved day to a CSV file and returns the number of rows.</summary>
    public int ExportCsv(string file)
    {
        DateOnly today; IReadOnlyDictionary<string, Usage> live;
        lock (gate) { today = day; live = Today(); }
        var days = store.Days().Where(d => d < today).Select(d => (d, store.Read(d, true))).Append((today, live));
        return UsageStore.WriteCsv(file, days);
    }

    /// <summary>Deletes days older than <paramref name="keepDays"/>. Zero keeps everything.</summary>
    public int Prune(int keepDays)
    {
        if (keepDays <= 0) return 0;
        DateOnly oldest;
        lock (gate) oldest = day.AddDays(-keepDays);
        connFiles.Delete(d => d < oldest);
        return store.Delete(d => d < oldest);
    }

    public void ClearHistory()
    {
        lock (gate) foreach (var a in apps.Values) a.TodayDown = a.TodayUp = 0;
        store.Delete(_ => true);
        ClearConnections();
    }

    /// <summary>
    /// Icons are sent only once per app; expandedId selects whose connections to include.
    /// With byCountry the connections of all apps are also summed up per country.
    /// </summary>
    public object Snapshot(string? expandedId, HashSet<string> iconsSent, bool fullChart, bool byCountry = false)
    {
        var locate = Locate;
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
                    proto = c.Udp ? "UDP" : "TCP", down = c.RateDown, up = c.RateUp, total = c.Down + c.Up,
                    country = locate?.Invoke(c.Remote)
                }).ToList() : null;
            var countries = byCountry && locate != null
                ? apps.Values.SelectMany(a => a.Conns.Values.Select(c => (App: a, Conn: c, Code: locate(c.Remote) ?? "")))
                    .GroupBy(x => x.Code).Select(g =>
                    {
                        var names = g.GroupBy(x => x.App).OrderByDescending(a => a.Sum(x => x.Conn.Down + x.Conn.Up)).Select(a => a.Key.Info.Name).ToList();
                        return new { code = g.Key, conns = g.Count(), down = g.Sum(x => x.Conn.RateDown), up = g.Sum(x => x.Conn.RateUp), apps = names.Take(10), appCount = names.Count };
                    }).ToList()
                : null;
            return new { type = "data", apps = list, expanded = expandedId, conns, countries, chart = fullChart ? chart.ToArray() : chart.TakeLast(1).ToArray(), full = fullChart };
        }
    }
}
