using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus;
internal sealed record Recorded(DateTimeOffset At, string Resolver, Performance Performance, bool Background = false);
internal sealed record Point(DateTimeOffset At, double? Dns, QueryStatus? DnsStatus, double? Gateway,
    bool GatewayTimeout, int Bytes);
internal sealed record Profile(Preferences Preferences, List<Recorded> History, List<Point> Points, DateTimeOffset LastChange);
internal sealed record DiagnosticsResult(string Adapter, QueryStatus? Dns, IPStatus? Gateway, bool? Https, string Conclusion);

internal sealed class Session
{
    private readonly IDnsProbe probe = new UdpDnsProbe(TimeSpan.FromMilliseconds(1400));
    private readonly RollingBudget budget = new();
    private SwitchPolicy switching = new();
    private readonly CancellationTokenSource lifetime = new();
    private DateTimeOffset nextMonitor = DateTimeOffset.MinValue;
    private DateTimeOffset nextEvaluation = DateTimeOffset.UtcNow.AddMinutes(3);
    private int runLength;
    private int sampleSequence;
    private DateTimeOffset lastLinkRead;
    private int linkInvalidated = 1;
    private string? contender;
    public Link[] Links { get; private set; } = [];
    public Link? Selected { get; private set; }
    public Profile Profile { get; private set; } = Empty();
    public string[] Games { get; private set; } = [];
    public bool ForceGaming { get; set; }
    public bool AutoDetect { get; set; } = true;
    public bool Gaming => ForceGaming || (AutoDetect && Games.Length != 0);
    public bool Paused { get; set; }
    public bool Busy { get; private set; }
    public bool Changing { get; private set; }
    public Resolver? Recommended { get; private set; }
    public DiagnosticsResult? Report { get; private set; }
    public string Status { get; private set; } = "Waiting for the first measurement";
    public List<string> Activity { get; } = [];
    public event Action? Changed;
    public event Action<Resolver>? Offer;
    private CancellationTokenSource? operation;
    private bool ticking;
    private bool stopped;

    private static Profile Empty() => new(new(), [], [], DateTimeOffset.MinValue);
    private string ProfilePath(Link link) => Path.Combine(Program.Data, "profiles", link.Key + ".json");
    public void Refresh(Link[] links, Guid? selected = null)
    {
        Links = links;
        Guid? preferred = selected ?? Selected?.Id;
        var now = links.FirstOrDefault(l => l.Id == preferred) ?? (preferred is null ? links.FirstOrDefault() : null);
        if (now?.Key == Selected?.Key)
        {
            Selected = now;
            return;
        }
        operation?.Cancel();
        Selected = now;
        switching = new();
        Recommended = null;
        Report = null;
        runLength = 0;
        sampleSequence = 0;
        nextMonitor = DateTimeOffset.UtcNow.AddSeconds(5);
        nextEvaluation = DateTimeOffset.UtcNow.AddMinutes(3);
        Profile = Empty();
        if (now is null) return;
        try
        {
            var profile = LocalStore.Read<Profile>(ProfilePath(now));
            if (profile is not null)
            {
                profile.Preferences.Validate();
                if (profile.History is null || profile.Points is null) throw new InvalidDataException("Profile history is missing.");
                Profile = profile;
            }
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or InvalidDataException or ArgumentException or NullReferenceException)
        {
            Log("Profile could not be read. Default settings loaded.");
        }
    }

    public void Configure(Preferences preferences)
    {
        preferences.Validate();
        if (Selected is null) throw new InvalidOperationException("Select an adapter first.");
        Profile = Profile with { Preferences = preferences };
        nextEvaluation = DateTimeOffset.UtcNow.AddMinutes(3);
        nextMonitor = DateTimeOffset.UtcNow.AddSeconds(5);
        switching = new();
        Recommended = null;
        Save();
    }

    public void ClearHistory()
    {
        Profile.History.Clear();
        Profile.Points.Clear();
        Report = null;
        Recommended = null;
        switching = new();
        Save();
    }

    private void Save()
    {
        if (Selected is { } link && link.Network != Guid.Empty) LocalStore.Write(ProfilePath(link), Profile);
    }

    public void Log(string message)
    {
        Activity.Insert(0, $"{DateTime.Now:t}  {message}");
        if (Activity.Count > 40) Activity.RemoveAt(Activity.Count - 1);
        Status = message;
    }

    public async Task Tick()
    {
        if (ticking || Busy || stopped) return;
        ticking = true;
        try
        {
            var clock = DateTimeOffset.UtcNow;
            bool refreshLinks = Interlocked.Exchange(ref linkInvalidated, 0) == 1 ||
                clock - lastLinkRead >= TimeSpan.FromSeconds(45);
            Link[] remembered = Links;
            bool detectGames = AutoDetect;
            var state = await Task.Run(() => (Links: refreshLinks ? Link.Read() : remembered,
                Games: detectGames ? GameProcesses() : []), lifetime.Token);
            if (refreshLinks) lastLinkRead = clock;
            if (Busy || stopped) return;
            Refresh(state.Links);
            bool wasGaming = Gaming;
            Games = state.Games;
            if (wasGaming != Gaming) ScheduleAfterGamingChange();
            var now = DateTimeOffset.UtcNow;
            if (Paused || Selected is not { Connected: true } link)
            {
                switching.Observe(null, now, Profile.LastChange, Profile.Preferences);
                Recommended = null;
                return;
            }
            if (now >= nextMonitor)
            {
                await Run(token => Monitor(link, token), "Measuring current connection");
                nextMonitor = DateTimeOffset.UtcNow + MonitoringPolicy.Interval(Profile.Preferences, Gaming, runLength);
            }
            if (now >= nextEvaluation && !Paused && !Gaming && Profile.Preferences.Mode == OperatingMode.Automatic && link.Writable && Selected?.Key == link.Key)
            {
                nextEvaluation = now.AddMinutes(5);
                await Run(token => Evaluate(link, token), "Evaluating alternatives");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log(error.Message); }
        finally { ticking = false; if (!stopped) Changed?.Invoke(); }
    }

    private async Task Monitor(Link link, CancellationToken token)
    {
        const int gatewayReserve = 256;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!budget.Reserve(now, Profile.Preferences.HourlyBytes, UdpDnsProbe.RequestBudget + gatewayReserve))
        {
            Status = "Monitoring paused until the rolling data budget frees up";
            return;
        }
        var endpoints = link.Endpoints(null);
        QuerySample? query = null;
        if (endpoints.Length != 0)
        {
            var endpoint = endpoints[sampleSequence++ % endpoints.Length];
            query = await probe.Query(endpoint.Destination, endpoint.Source, "example.com", false, token);
        }
        var ping = (link.Writable || link.Gateway?.IsIPv6LinkLocal == true) ? await Gateway(link, token) : null;
        if (Selected?.Key != link.Key || stopped) return;
        runLength = query?.Status == QueryStatus.Success ? Math.Min(10, Math.Max(runLength, 0) + 1) : -1;
        Profile.Points.Add(new(now, query?.Status == QueryStatus.Success ? query.Milliseconds : null, query?.Status,
            ping?.Status == IPStatus.Success ? ping.RoundtripTime : null, ping?.Status == IPStatus.TimedOut,
            (query?.EstimatedBytes ?? 0) + (ping is null ? 0 : ping.Status == IPStatus.Success ? 128 : 64)));
        Profile.Points.RemoveAll(p => p.At < now.AddDays(-2));
        Save();
        if (query is { Status: not QueryStatus.Success }) Log($"Configured resolver probe ended with {query.Status}.");
        else Status = "Monitoring connection";
    }

    private static async Task<PingReply?> Gateway(Link link, CancellationToken token)
    {
        if (link.Gateway is not { } gateway) return null;
        try
        {
            using var ping = new Ping();
            return await ping.SendPingAsync(gateway, TimeSpan.FromMilliseconds(900), new byte[16],
                new PingOptions(64, false), token);
        }
        catch (PingException) { return null; }
    }

    private async Task<Performance> Measure(Link link, Resolver? provider, CancellationToken token, bool ipv4Only = false) =>
        await Task.Run(() => new Benchmark(probe).Run(link.Endpoints(provider).Where(pair => !ipv4Only || pair.Destination.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork), token), token);

    private void Record(Resolver? provider, Performance result, bool background = false)
    {
        Profile.History.Insert(0, new(DateTimeOffset.UtcNow, provider?.Id ?? "current", result, background));
        if (Profile.History.Count > 500) Profile.History.RemoveRange(500, Profile.History.Count - 500);
        Save();
    }

    public Task Benchmark(Resolver[] candidates) => Run(async token =>
    {
        var link = NeedLink();
        foreach (var candidate in candidates)
        {
            Status = "Benchmarking " + candidate.Name;
            Changed?.Invoke();
            var result = await Measure(link, candidate, token);
            token.ThrowIfCancellationRequested();
            Record(candidate, result);
            Log(candidate.Name + " · " + result.Explanation);
        }
    }, "Starting DNS benchmark");

    public Resolver? OptimizedResolver { get; private set; }
    public string OptimizationSummary { get; private set; } = "";

    public Task Optimize(string? requestedPolicy) => Run(async token =>
    {
        var selected = NeedLink();
        if (Gaming) throw new InvalidOperationException("Exit Gaming Mode to apply DNS.");
        var link = (await Task.Run(Link.Read, token)).SingleOrDefault(item => item.Id == selected.Id);
        if (link is null || link.Key != selected.Key || link.V4 is null || !link.Writable)
            throw new InvalidOperationException("One-click optimization needs one safely identified routed IPv4 adapter.");
        var active = link.V4Provider;
        string policy = requestedPolicy ?? active?.Filter ?? "Threat blocking";
        var eligible = Resolver.Catalog.Where(item => item.Filter == policy).ToArray();
        if (eligible.Length == 0) throw new InvalidOperationException("No resolver matches the selected filtering policy.");
        OptimizedResolver = null;
        OptimizationSummary = "";
        var results = new List<(Resolver Resolver, Performance Initial, Performance Verified)>();
        foreach (var resolver in eligible)
        {
            Status = $"Testing both IPv4 servers for {resolver.Name}";
            Changed?.Invoke();
            var initial = await Measure(link, resolver, token, ipv4Only: true);
            Record(resolver, initial);
            if (!OptimizationPolicy.PassedRound(initial)) continue;
            await Task.Delay(TimeSpan.FromMilliseconds(850), token);
            Status = $"Rechecking {resolver.Name} for stability";
            Changed?.Invoke();
            var verified = await Measure(link, resolver, token, ipv4Only: true);
            Record(resolver, verified);
            if (OptimizationPolicy.Stable(initial, verified)) results.Add((resolver, initial, verified));
        }
        if (results.Count == 0)
        {
            Log("None of the tested IPv4 pairs passed both stability rounds. DNS settings stayed as they were.");
            return;
        }
        var best = results.OrderByDescending(item => OptimizationPolicy.Rank(item.Initial, item.Verified))
            .ThenBy(item => Math.Max(item.Initial.P95!.Value, item.Verified.P95!.Value)).First();
        var winner = best.Resolver;
        OptimizedResolver = winner;
        OptimizationSummary = $"{best.Initial.Successes + best.Verified.Successes}/{best.Initial.Count + best.Verified.Count} valid DNS answers across both servers and two rounds. " +
            $"Worst-round median {Math.Max(best.Initial.Median!.Value, best.Verified.Median!.Value):F1} ms · " +
            $"worst-round p95 {Math.Max(best.Initial.P95!.Value, best.Verified.P95!.Value):F1} ms.";
        Status = $"{winner.Name} passed both rounds. Waiting for Windows approval.";
        Changed?.Invoke();
        await ChangeCore(link, winner, token, ipv4Only: true);
    }, "Starting IPv4 optimization");


    private async Task Evaluate(Link link, CancellationToken token)
    {
        var baselineProvider = link.Provider;
        if (baselineProvider is null)
        {
            Status = "Automatic optimization needs a known current filtering policy. Pick a provider manually to enable comparisons.";
            return;
        }
        var options = Resolver.Catalog.Where(r => r.Filter == baselineProvider.Filter && r.Id != baselineProvider.Id);
        Resolver[] candidates = options.FirstOrDefault(r => r.Id == contender) is { } existing ? [existing] :
            MonitoringPolicy.Candidates(options, 2);
        if (candidates.Length == 0) return;
        int attempts = link.Endpoints(null).Length * Nexus.Benchmark.Names.Length * 2 +
            candidates.Sum(r => link.Endpoints(r).Length * Nexus.Benchmark.Names.Length * 2);
        var now = DateTimeOffset.UtcNow;
        if (!budget.Reserve(now, Profile.Preferences.HourlyBytes, attempts * UdpDnsProbe.RequestBudget))
        {
            Status = "Automatic evaluation is waiting for the rolling data budget.";
            return;
        }
        var baseline = await Measure(link, null, token);
        Record(baselineProvider, baseline, background: true);
        var better = new List<(Resolver Resolver, Performance Result)>();
        foreach (Resolver candidate in candidates)
        {
            var result = await Measure(link, candidate, token);
            Record(candidate, result);
            if (MonitoringPolicy.Better(result, baseline, Profile.Preferences)) better.Add((candidate, result));
        }
        var winner = better.OrderByDescending(entry => entry.Result.Score).FirstOrDefault().Resolver;
        contender = winner?.Id;
        if (Recommended?.Id != winner?.Id) Recommended = null;
        var lastChange = Profile.LastChange;
        if (File.Exists(Program.JournalPath(link.Id)))
        {
            var journal = LocalStore.Read<Journal>(Program.JournalPath(link.Id));
            if (journal?.Pending == true) { Log("Recover the interrupted DNS change before optimizing."); return; }
            if (journal is not null && journal.Changed > lastChange) lastChange = journal.Changed;
        }
        if (switching.Observe(winner?.Id, now, lastChange, Profile.Preferences) && winner is not null)
        {
            bool newOffer = Recommended?.Id != winner.Id;
            Recommended = winner;
            Log($"Recommended {winner.Name} after two benchmark rounds.");
            if (newOffer && Profile.Preferences.OfferApply && !Gaming && !Paused) Offer?.Invoke(winner);
        }
    }

    public Task Diagnose() => Run(async token =>
    {
        if (Selected is not { Connected: true } link)
        {
            Report = new("Selected adapter", null, null, null, "No active routed connection. Check Wi-Fi or Ethernet and confirm Windows assigned an address and a gateway.");
            return;
        }
        Status = "Checking configured DNS";
        Changed?.Invoke();
        var endpoints = link.Endpoints(null);
        var samples = new List<QuerySample>();
        foreach (var endpoint in endpoints.Take(4))
            samples.Add(await probe.Query(endpoint.Destination, endpoint.Source, "example.com", false, token));
        QueryStatus? dns = samples.Count == 0 ? null : samples.FirstOrDefault(s => s.Status == QueryStatus.Success)?.Status ?? samples[0].Status;
        Status = "Checking gateway and HTTPS";
        Changed?.Invoke();
        var ping = await Gateway(link, token);
        bool https = await WinAdapter.CheckHttps(link, token);
        string conclusion = https && dns == QueryStatus.Success
            ? "The selected connection completed the DNS and HTTPS checks."
            : !https && dns == QueryStatus.Success
                ? "DNS returned a valid answer but HTTPS did not complete. Check the captive portal, proxy, or internet route."
                : https ? "HTTPS worked while configured UDP DNS failed. Local caching, encrypted DNS, or UDP filtering may explain the difference."
                : "The checks did not establish internet access. Check adapter configuration and gateway access, then retry.";
        if (ping?.Status == IPStatus.Success && ping.RoundtripTime >= 30)
            conclusion += " The gateway RTT was elevated for this sample. Review Live Monitor for a sustained pattern.";
        if (ping?.Status == IPStatus.TimedOut)
            conclusion += " The gateway did not answer ICMP. Some gateways ignore ICMP.";
        Report = new("Selected adapter", dns, ping?.Status, https, conclusion);
        Log("Diagnostic checks finished.");
    }, "Starting diagnostics");

    public Task Apply(Resolver? resolver) => Run(async token =>
    {
        var link = resolver is null ? Selected ?? throw new InvalidOperationException("Select an adapter.") : NeedLink();
        if (resolver is not null && Gaming) throw new InvalidOperationException("DNS changes are deferred while gaming mode is active.");
        if (resolver is not null && !link.Writable)
            throw new InvalidOperationException("DNS changes require a single safely identified routed connection.");
        if (resolver is not null && Profile.Preferences.Mode == OperatingMode.MonitorOnly)
            throw new InvalidOperationException("Choose Manual selection or Automatic optimization in Settings before applying DNS.");
        await ChangeCore(link, resolver, token);
    }, resolver is null ? "Waiting for Windows to restore DNS" : "Waiting for Windows to apply DNS");

    private async Task ChangeCore(Link link, Resolver? resolver, CancellationToken token, bool ipv4Only = false)
    {
        if (resolver is not null && Gaming) throw new InvalidOperationException("Exit Gaming Mode to apply DNS.");
        token.ThrowIfCancellationRequested();
        Changing = true;
        Changed?.Invoke();
        try
        {
            bool success = await Program.Change(link, resolver, ipv4Only);
            if (!success)
            {
                Log("DNS wasn't applied. Aven kept any recovery information for the next attempt.");
                return;
            }
            Profile = Profile with { LastChange = DateTimeOffset.UtcNow,
                Preferences = resolver is null ? Profile.Preferences :
                    Profile.Preferences with { Preferred = resolver.Id } };
            Recommended = null;
            switching = new();
            Save();
            Link[] links = await Task.Run(Link.Read);
            Refresh(links);
            Log(resolver is null ? "Saved DNS settings restored." : $"{resolver.Name} applied and verified.");
        }
        finally { Changing = false; }
    }

    private Link NeedLink() => Selected is { Connected: true } link ? link :
        throw new InvalidOperationException("Select a connected adapter.");

    private async Task Run(Func<CancellationToken, Task> action, string label)
    {
        if (Busy || stopped) return;
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation = current;
        Busy = true;
        Status = label;
        Changed?.Invoke();
        try { await action(current.Token); }
        catch (OperationCanceledException) { Log("Operation canceled."); }
        catch (Exception error) { Log(error.Message); }
        finally { operation = null; Busy = false; if (!stopped) Changed?.Invoke(); }
    }

    public void DelayForGaming() => nextMonitor = DateTimeOffset.UtcNow.AddSeconds(Profile.Preferences.GamingSeconds);

    internal static DateTimeOffset NextProbeAfterGamingChange(DateTimeOffset now, Preferences preferences, bool gaming) =>
        now.AddSeconds(gaming ? preferences.GamingSeconds : preferences.IntervalSeconds);

    public void ScheduleAfterGamingChange() =>
        nextMonitor = NextProbeAfterGamingChange(DateTimeOffset.UtcNow, Profile.Preferences, Gaming);
    public void Cancel() { if (!Changing) operation?.Cancel(); }
    public Session()
    {
        NetworkChange.NetworkAddressChanged += AddressChanged;
        NetworkChange.NetworkAvailabilityChanged += AvailabilityChanged;
    }

    private void AddressChanged(object? sender, EventArgs args) => Interlocked.Exchange(ref linkInvalidated, 1);
    private void AvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args) => Interlocked.Exchange(ref linkInvalidated, 1);
    public void Stop()
    {
        stopped = true;
        NetworkChange.NetworkAddressChanged -= AddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= AvailabilityChanged;
        lifetime.Cancel();
    }
    public int MeasuredBytes(TimeSpan range)
    {
        var since = DateTimeOffset.UtcNow - range;
        return Profile.Points.Where(p => p.At >= since).Sum(p => p.Bytes) +
            Profile.History.Where(h => h.Background && h.At >= since).Sum(h => h.Performance.Bytes);
    }
    public int ReservedBytes => budget.Used(DateTimeOffset.UtcNow);

    private static string[] GameProcesses()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["RobloxPlayerBeta"] = "Roblox", ["RobloxPlayerLauncher"] = "Roblox",
            ["FortniteClient-Win64-Shipping"] = "Fortnite", ["Minecraft.Windows"] = "Minecraft for Windows",
            ["Minecraft"] = "Minecraft"
        };
        var found = new HashSet<string>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (names.TryGetValue(process.ProcessName, out string? game)) found.Add(game);
                    if (process.ProcessName == "javaw" && process.MainWindowTitle.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase))
                        found.Add("Minecraft Java Edition");
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return found.Order().ToArray();
    }
}
