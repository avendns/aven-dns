using System.Net;
using System.Net.Sockets;
using Nexus;

var tests = new (string Name, Func<Task> Test)[]
{
    ("Valid, malformed and truncated DNS datagrams", Wire),
    ("UDP success against a local mock, bounded timeout and cancellation", Transport),
    ("Reliability ordering, latency statistics and sample minima", Score),
    ("Candidate sampling and documented address families", Candidates),
    ("Two complete IPv4 rounds with stable latency", Optimize),
    ("Adaptive intervals and sustained cooldown policy", Switch),
    ("Rolling data budget and concurrent reservations", Budget),
    ("Concurrent benchmark work limit and cancellation", Concurrency),
    ("Configuration success and exact restoration", Restore),
    ("Partial write and failed verification rollback", Rollback),
    ("Interrupted transaction recovery in a new instance", Recovery),
    ("Interrupted restore recovery", InterruptedRestore),
    ("External configuration change blocks restore", External),
    ("Profile key restriction prevents cross-connection application", Profile),
    ("Stale journal archived when original DNS is already back", StaleOriginal),
    ("Pending transaction automatically repaired before a new apply", RepairAndApply),
    ("Automatic repair preserves changed and foreign DNS", GuardRecovery),
    ("Transient connectivity verification retries once", RetryVerification),
    ("Third-party DNS changes during verification are preserved", ExternalDuringVerify),
    ("Atomic storage and invalid settings rejection", Storage)
};
int failed = 0;
foreach (var (name, test) in tests)
{
    try { await test(); Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { failed++; Console.WriteLine($"FAIL {name}\n{error}"); }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
return failed == 0 ? 0 : 1;

static void Require(bool result)
{
    if (!result) throw new InvalidOperationException("Assertion failed.");
}
static async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
static byte[] Answer(byte[] request)
{
    byte[] result = [.. request, 192, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 192, 0, 2, 1];
    result[2] = 129;
    result[3] = 128;
    result[7] = 1;
    return result;
}
static Task Wire()
{
    const string name = "example.com";
    byte[] packet = Answer(DnsWire.Query(name, 373));
    Require(DnsWire.Validate(packet, 373, name) == QueryStatus.Success);
    Require(DnsWire.Validate(packet, 374, name) == QueryStatus.Malformed);
    Require(DnsWire.Validate(packet, 373, "example.org") == QueryStatus.Malformed);
    Require(DnsWire.Validate(packet.AsSpan(0, packet.Length - 1), 373, name) == QueryStatus.Malformed);
    byte[] pointer = (byte[])packet.Clone();
    pointer[^15] = 250;
    Require(DnsWire.Validate(pointer, 373, name) == QueryStatus.Malformed);
    byte[] noRecursionFlag = (byte[])packet.Clone();
    noRecursionFlag[3] = 0;
    Require(DnsWire.Validate(noRecursionFlag, 373, name) == QueryStatus.Success);
    byte[] failures = (byte[])packet.Clone();
    failures[3] = 131;
    Require(DnsWire.Validate(failures, 373, name) == QueryStatus.ResolutionFailure);
    failures[2] |= 2;
    Require(DnsWire.Validate(failures.AsSpan(0, failures.Length - 1), 373, name) == QueryStatus.ResolutionFailure);
    packet.AsSpan(packet.Length - 4).Clear();
    Require(DnsWire.Validate(packet, 373, name) == QueryStatus.ResolutionFailure);
    return Task.CompletedTask;
}
static async Task Transport()
{
    using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    using var testLimit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    int port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
    var probe = new UdpDnsProbe(TimeSpan.FromMilliseconds(200), port);
    var query = probe.Query(IPAddress.Loopback, IPAddress.Loopback, "example.com", false, testLimit.Token);
    var request = await server.ReceiveAsync(testLimit.Token);
    await server.SendAsync(Answer(request.Buffer), request.RemoteEndPoint, testLimit.Token);
    Require((await query).Status == QueryStatus.Success);
    Require((await probe.Query(IPAddress.Loopback, IPAddress.Loopback, "example.com", false, testLimit.Token)).Status == QueryStatus.Timeout);
    using var cancellation = new CancellationTokenSource(40);
    await Throws<OperationCanceledException>(() => probe.Query(IPAddress.Loopback, IPAddress.Loopback, "example.com", false, cancellation.Token));
}
static Performance Sample(double latency, int successes = 16)
{
    return Performance.From(Enumerable.Range(0, 16).Select(i => i < successes
        ? new QuerySample(QueryStatus.Success, latency, 128, i % 2 == 1)
        : new QuerySample(QueryStatus.Timeout, 1000, 65, i % 2 == 1)).ToArray());
}
static Task Score()
{
    var reliable = Sample(190);
    var unreliable = Sample(1, 11);
    Require(reliable.Score > unreliable.Score && reliable.Reliability == 1);
    Require(unreliable.Timeouts == 5 && unreliable.Successes == 11);
    var measured = Performance.From(Enumerable.Range(1, 20).Select(i => new QuerySample(QueryStatus.Success, i, 80, i % 2 == 0)).ToArray());
    Require(measured.Median == 10.5 && measured.Average == 10.5 && measured.P95 == 19);
    Require(measured.FirstMedian == 10 && measured.RepeatMedian == 11);
    Require(MonitoringPolicy.Better(Sample(30), Sample(55), new Preferences()));
    Require(!MonitoringPolicy.Better(unreliable, reliable, new Preferences()));
    Require(!MonitoringPolicy.Better(reliable with { Count = 12, Successes = 12 }, Sample(200), new Preferences()));
    return Task.CompletedTask;
}
static Task Candidates()
{
    var options = Resolver.Catalog;
    Require(options.Count == 12 && options.Select(r => r.Id).Distinct().Count() == options.Count);
    Require(options.All(r => r.V4.All(ip => ip.AddressFamily == AddressFamily.InterNetwork) &&
        r.V6.All(ip => ip.AddressFamily == AddressFamily.InterNetworkV6)));
    var regional = options.Where(r => r.IsIranian).ToArray();
    Require(regional.Length == 2 && regional.All(r => r.V6.Length == 0));
    Require(regional.Single(r => r.Id == "shecan").V4.Select(ip => ip.ToString()).SequenceEqual(["178.22.122.100", "185.51.200.2"]));
    Require(regional.Single(r => r.Id == "begzar").V4.Select(ip => ip.ToString()).SequenceEqual(["185.55.226.26", "185.55.225.25"]));
    var result = MonitoringPolicy.Candidates(options.Concat(options), 4, new Random(11));
    Require(result.Length == 4 && result.Distinct().Count() == 4 && result.All(options.Contains));
    Require(!result.SequenceEqual(MonitoringPolicy.Candidates(options, 4, new Random(22))));
    return Task.CompletedTask;
}
static Task Optimize()
{
    Require(OptimizationPolicy.Stable(Sample(50), Sample(52)));
    Require(!OptimizationPolicy.Stable(Sample(50), Sample(52, 15)));
    Require(!OptimizationPolicy.Stable(Sample(10), Sample(200)));
    Require(!OptimizationPolicy.Stable(Sample(50) with { P95 = 275 }, Sample(52)));
    Require(!OptimizationPolicy.Stable(Sample(50) with { Count = 32 }, Sample(50)));
    Require(OptimizationPolicy.Rank(Sample(20), Sample(40)) > OptimizationPolicy.Rank(Sample(9), Sample(105)));
    return Task.CompletedTask;
}
static Task Switch()
{
    var prefs = new Preferences();
    var policy = new SwitchPolicy();
    var now = DateTimeOffset.UtcNow;
    Require(!policy.Observe("one", now, now.AddMinutes(-40), prefs));
    Require(!policy.Observe("two", now, now.AddMinutes(-40), prefs));
    Require(policy.Observe("two", now, now.AddMinutes(-40), prefs));
    Require(!policy.Observe("two", now, now.AddMinutes(-5), prefs));
    Require(!policy.Observe("two", now, now.AddMinutes(-40), prefs));
    Require(MonitoringPolicy.Interval(prefs, false, 7) == TimeSpan.FromSeconds(180));
    Require(MonitoringPolicy.Interval(prefs, false, -1) == TimeSpan.FromSeconds(30));
    Require(MonitoringPolicy.Interval(prefs, true, -1) == TimeSpan.FromSeconds(180));
    return Task.CompletedTask;
}
static Task Budget()
{
    var budget = new RollingBudget();
    var now = DateTimeOffset.UtcNow;
    int accepted = 0;
    Parallel.For(0, 200, _ => { if (budget.Reserve(now, 10_000, 100)) Interlocked.Increment(ref accepted); });
    Require(accepted == 100 && budget.Used(now) == 10_000);
    Require(!budget.Reserve(now.AddMinutes(59), 10_000, 100));
    Require(budget.Reserve(now.AddHours(1), 10_000, 100) && budget.Used(now.AddHours(1)) == 100);
    return Task.CompletedTask;
}
static async Task Concurrency()
{
    var fake = new MockProbe();
    var benchmark = new Benchmark(fake);
    var addresses = Enumerable.Repeat((IPAddress.Loopback, IPAddress.Loopback), 9);
    var result = await benchmark.Run(addresses, CancellationToken.None);
    Require(result.Successes == 72 && fake.Peak == 4);
    using var cancel = new CancellationTokenSource(25);
    await Throws<OperationCanceledException>(() => benchmark.Run(addresses, cancel.Token));
    Require((await benchmark.Run(addresses.Take(1), CancellationToken.None)).Successes == 8);
}
static async Task Restore()
{
    using var fixture = new Fixture();
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    Require(fixture.Adapter.Read().Same(fixture.Target));
    Require(fixture.Transaction.Recoverable?.Original.Same(fixture.Original) == true);
    await fixture.Transaction.Restore();
    Require(fixture.Adapter.Read().Same(fixture.Original) && !File.Exists(fixture.Path));
}
static async Task Rollback()
{
    using var fixture = new Fixture();
    fixture.Adapter.Partial = true;
    await Throws<InvalidOperationException>(() => fixture.Transaction.Apply(fixture.Key, fixture.Target));
    Require(fixture.Adapter.Read().Same(fixture.Original) && !File.Exists(fixture.Path));
    fixture.Adapter.BadVerification = true;
    await Throws<InvalidOperationException>(() => fixture.Transaction.Apply(fixture.Key, fixture.Target));
    Require(fixture.Adapter.Read().Same(fixture.Original) && !File.Exists(fixture.Path));
}
static async Task Recovery()
{
    using var fixture = new Fixture();
    fixture.Adapter.BadVerification = true;
    fixture.Adapter.BlockOriginal = true;
    await Throws<AggregateException>(() => fixture.Transaction.Apply(fixture.Key, fixture.Target));
    Require(fixture.Transaction.Recoverable?.Pending == true);
    fixture.Adapter.BlockOriginal = false;
    var recovered = new DnsTransaction(fixture.Adapter, fixture.Id, fixture.Path);
    await recovered.Restore();
    Require(fixture.Adapter.Read().Same(fixture.Original) && !File.Exists(fixture.Path));
}
static async Task InterruptedRestore()
{
    using var fixture = new Fixture();
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    fixture.Adapter.Partial = true;
    await Throws<IOException>(fixture.Transaction.Restore);
    Require(fixture.Transaction.Recoverable?.Pending == true);
    await fixture.Transaction.Restore();
    Require(fixture.Adapter.Read().Same(fixture.Original) && !File.Exists(fixture.Path));
}
static async Task External()
{
    using var fixture = new Fixture();
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    await fixture.Adapter.Write(new(["8.8.8.8"], null));
    await Throws<InvalidOperationException>(fixture.Transaction.Restore);
    Require(File.Exists(fixture.Path));
}
static async Task Profile()
{
    using var fixture = new Fixture();
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    await Throws<InvalidOperationException>(() => fixture.Transaction.Apply(new string('B', 64), fixture.Target));
    Require(fixture.Adapter.Read().Same(fixture.Target));
}
static async Task StaleOriginal()
{
    using var fixture = new Fixture();
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    await fixture.Adapter.Write(fixture.Original);
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    Require(fixture.Adapter.Read().Same(fixture.Target));
    Require(fixture.Transaction.Recoverable?.Original.Same(fixture.Original) == true);
    Require(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(fixture.Path)!, "archive")).Length == 1);
}

static async Task RepairAndApply()
{
    using var fixture = new Fixture();
    fixture.Adapter.BadVerification = true;
    fixture.Adapter.BlockOriginal = true;
    await Throws<AggregateException>(() => fixture.Transaction.Apply(fixture.Key, fixture.Target));
    fixture.Adapter.BadVerification = false;
    fixture.Adapter.BlockOriginal = false;
    var replacement = new DnsSettings(["8.8.8.8", "8.8.4.4"], fixture.Original.V6);
    await fixture.Transaction.Apply(fixture.Key, recovered =>
    {
        Require(recovered.Same(fixture.Original));
        return replacement;
    });
    Require(fixture.Adapter.Read().Same(replacement));
    Require(fixture.Transaction.Recoverable?.Pending == false);
    await fixture.Transaction.Restore();
    Require(fixture.Adapter.Read().Same(fixture.Original));
}

static async Task GuardRecovery()
{
    using var fixture = new Fixture();
    fixture.Adapter.BadVerification = true;
    fixture.Adapter.BlockOriginal = true;
    await Throws<AggregateException>(() => fixture.Transaction.Apply(fixture.Key, fixture.Target));
    fixture.Adapter.BlockOriginal = false;
    await Throws<InvalidOperationException>(() => fixture.Transaction.Repair(new string('B', 64)));
    Require(fixture.Adapter.Read().Same(fixture.Target));
    var external = new DnsSettings([fixture.Target.V4![0]], fixture.Target.V6);
    await fixture.Adapter.Write(external);
    await Throws<InvalidOperationException>(() => fixture.Transaction.Repair(fixture.Key));
    Require(fixture.Adapter.Read().Same(external) && fixture.Transaction.Recoverable?.Pending == true);
}

static async Task RetryVerification()
{
    using var fixture = new Fixture();
    fixture.Adapter.TransientFailures = 1;
    await fixture.Transaction.Apply(fixture.Key, fixture.Target);
    Require(fixture.Adapter.Read().Same(fixture.Target) && fixture.Adapter.Verifications == 2);
    fixture.Adapter.TransientFailures = 2;
    await Throws<InvalidOperationException>(() => fixture.Transaction.Apply(fixture.Key,
        new DnsSettings(["8.8.8.8"], fixture.Target.V6)));
    Require(fixture.Adapter.Read().Same(fixture.Target) && fixture.Adapter.Verifications == 4);
}

static async Task ExternalDuringVerify()
{
    using var fixture = new Fixture();
    var external = new DnsSettings(["8.8.8.8"], fixture.Original.V6);
    fixture.Adapter.ChangedDuringVerification = external;
    await Throws<AggregateException>(() => fixture.Transaction.Apply(fixture.Key, fixture.Target));
    Require(fixture.Adapter.Read().Same(external) && fixture.Transaction.Recoverable?.Pending == true);
}

static async Task Storage()
{
    using var fixture = new Fixture();
    var prefs = new Preferences(OperatingMode.Automatic);
    LocalStore.Write(fixture.Path, prefs);
    var replacement = prefs with { HourlyBytes = 950_000 };
    LocalStore.Write(fixture.Path, replacement);
    Require(LocalStore.Read<Preferences>(fixture.Path) == replacement);
    Require(Directory.GetFiles(System.IO.Path.GetDirectoryName(fixture.Path)!).Length == 1);
    await Throws<InvalidDataException>(() => { (prefs with { IntervalSeconds = 1 }).Validate(); return Task.CompletedTask; });
    await Throws<InvalidDataException>(() => { (prefs with { Mode = (OperatingMode)45 }).Validate(); return Task.CompletedTask; });
    await Throws<InvalidDataException>(() => { new DnsSettings(["::1"], null).Validate(); return Task.CompletedTask; });
}

sealed class MockProbe : IDnsProbe
{
    private int active;
    private int peak;
    public int Peak => peak;
    public async Task<QuerySample> Query(IPAddress endpoint, IPAddress source, string name, bool repeat, CancellationToken token)
    {
        int count = Interlocked.Increment(ref active);
        int current;
        do { current = peak; } while (count > current && Interlocked.CompareExchange(ref peak, count, current) != current);
        try { await Task.Delay(9, token); return new(QueryStatus.Success, 10, 100, repeat); }
        finally { Interlocked.Decrement(ref active); }
    }
}
sealed class MockAdapter : IAdapterDns
{
    private readonly DnsSettings original;
    private DnsSettings current;
    public MockAdapter(DnsSettings initial) { original = initial; current = initial; }
    public bool Partial { get; set; }
    public bool BadVerification { get; set; }
    public bool BlockOriginal { get; set; }
    public DnsSettings Read() => current;
    public Task Write(DnsSettings settings)
    {
        if (BlockOriginal && settings.Same(original)) throw new IOException("Rollback write failed.");
        if (Partial)
        {
            Partial = false;
            current = current with { V4 = settings.V4 };
            throw new IOException("Second family write failed.");
        }
        current = settings;
        return Task.CompletedTask;
    }
    public int TransientFailures { get; set; }
    public int Verifications { get; private set; }
    public DnsSettings? ChangedDuringVerification { get; set; }
    public Task Verify(DnsSettings settings)
    {
        Verifications++;
        if (ChangedDuringVerification is { } changed)
        {
            current = changed;
            throw new IOException("Windows settings changed.");
        }
        if (TransientFailures > 0)
        {
            TransientFailures--;
            throw new DnsConnectivityException("Temporary connectivity check failure.");
        }
        return BadVerification ? Task.FromException(new IOException("HTTPS failed.")) : Task.CompletedTask;
    }
}
sealed class Fixture : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("nexus-tests");
    public readonly Guid Id = Guid.NewGuid();
    public string Path => System.IO.Path.Combine(folder.FullName, "journal.json");
    public string Key => new('A', 64);
    public DnsSettings Original { get; } = new(null, ["2001:db8::53"]);
    public DnsSettings Target { get; } = new(["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111"]);
    public MockAdapter Adapter { get; }
    public DnsTransaction Transaction { get; }
    public Fixture()
    {
        Adapter = new(Original);
        Transaction = new(Adapter, Id, Path);
    }
    public void Dispose() => folder.Delete(recursive: true);
}
