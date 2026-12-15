using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Nexus;
internal static class Program
{
    internal static string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nexus DNS");
    internal static string JournalPath(Guid adapter) => Path.Combine(Data, "recovery", adapter.ToString("N") + ".json");
    private static string Sid => WindowsIdentity.GetCurrent().User!.Value;
    private static bool Elevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--traffic")
            return Elevated && int.TryParse(args[3], out int caller) ? TrafficCapture.Run(args[1], args[2], caller) : 2;
        if (args.Length == 2 && args[0] == "--traffic-pipe-check")
        {
            try { TrafficCapture.TestTransport(); File.WriteAllText(args[1], "Traffic helper pipe and process identity checks passed."); return 0; }
            catch (Exception error) { File.WriteAllText(args[1], error.ToString()); return 1; }
        }
        if (args.Length > 0 && args[0] == "--configure")
            return Configure(args);
        if (args.Length > 0 && args[0] == "--snapshot")
        {
            try
            {
                File.WriteAllLines(args[1], Link.Read().Select(l =>
                    $"Connected={l.Connected}, identified={l.Network != Guid.Empty}, writable={l.Writable}, IPv4={l.V4 is not null}, IPv6={l.V6 is not null}"));
                return 0;
            }
            catch (Exception error) { File.WriteAllText(args[1], error.ToString()); return 1; }
        }
        if (args.Length == 2 && args[0] == "--live-check")
        {
            try
            {
                var link = Link.Read().FirstOrDefault(item => item.Connected);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                if (link is null) { File.WriteAllText(args[1], "No routed adapter available."); return 1; }
                var benchmark = new Benchmark(new UdpDnsProbe(TimeSpan.FromMilliseconds(1200)));
                var lines = new System.Collections.Generic.List<string>();
                foreach (string candidate in new[] { "current", "shecan", "begzar" })
                {
                    var provider = Resolver.Catalog.FirstOrDefault(r => r.Id == candidate);
                    var routes = link.Endpoints(provider).Where(pair => pair.Destination.AddressFamily ==
                        System.Net.Sockets.AddressFamily.InterNetwork).Take(2);
                    var performance = benchmark.Run(routes, timeout.Token).GetAwaiter().GetResult();
                    lines.Add($"{candidate}: {performance.Explanation} · estimated {performance.Bytes:N0} B");
                }
                File.WriteAllLines(args[1], lines);
                return 0;
            }
            catch (Exception error) { File.WriteAllText(args[1], error.ToString()); return 1; }
        }

        using var lockInstance = new Mutex(true, @"Local\Nexus.DNS.App." + Sid, out bool first);
        if (!first) return 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dashboard = new Dashboard();
        if (args.Length == 2 && args[0] == "--smoke")
        {
            dashboard.PrepareSmoke();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            var elapsed = Stopwatch.StartNew();
            using var process = Process.GetCurrentProcess();
            TimeSpan idleStart = TimeSpan.Zero;
            timer.Tick += (_, _) =>
            {
                try
                {
                    using var process = Process.GetCurrentProcess();
                    if (idleStart == TimeSpan.Zero)
                    {
                        File.WriteAllText(args[1], dashboard.SmokePages(Path.ChangeExtension(args[1], ".png")));
                        idleStart = process.TotalProcessorTime;
                        elapsed.Restart();
                        return;
                    }
                    if (elapsed.Elapsed < TimeSpan.FromSeconds(30)) return;
                    process.Refresh();
                    double cpu = 100 * (process.TotalProcessorTime - idleStart).TotalSeconds / elapsed.Elapsed.TotalSeconds;
                    File.AppendAllText(args[1], $"\nIdle window {elapsed.Elapsed.TotalSeconds:F2} s, {cpu:F3}% one logical CPU, " +
                        $"{cpu / Environment.ProcessorCount:F3}% across {Environment.ProcessorCount} logical processors, {process.WorkingSet64 / 1048576.0:F1} MiB working set, {process.PrivateMemorySize64 / 1048576.0:F1} MiB private bytes.\n");
                    timer.Stop();
                    dashboard.Exit();
                }
                catch (Exception error)
                {
                    File.WriteAllText(args[1], error.ToString());
                    timer.Stop();
                    dashboard.Exit();
                }
            };
            timer.Start();
        }

        app.Run(dashboard);
        return 0;
    }

    private static int Configure(string[] args)
    {
        if (args.Length != 6 || !Elevated || args[1] != Sid || !Guid.TryParseExact(args[2], "N", out var id) ||
            args[3].Length != 64 || args[3].Any(ch => !Uri.IsHexDigit(ch))) return 2;
        try
        {
            using var configuration = new Mutex(false, @"Local\Nexus.DNS.Configuration." + Sid);
            bool acquired;
            try { acquired = configuration.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new InvalidOperationException("A DNS transaction is already in progress.");
            try
            {
                var link = Link.Read().SingleOrDefault(l => l.Id == id) ?? throw new IOException("The selected adapter is missing.");
                // Resolve once so the adapter mode and endpoints cannot diverge if the library changes.
                var provider = args[4] is "apply" or "apply4" ? ProviderLibrary.Find(args[5]) : null;
                var adapter = new WinAdapter(id, args[3], ipv4Only: args[4] == "apply4" || provider is { V6.Length: 0 }, guardConnection: args[4] != "restore");
                var transaction = new DnsTransaction(adapter, id, JournalPath(id));
                if (args[4] == "restore" && args[5] == "-")
                    transaction.Restore().GetAwaiter().GetResult();
                else if (provider is not null)
                {
                    if (!link.Writable || link.Key != args[3]) throw new IOException("The current network cannot be safely identified for a DNS change.");

                    transaction.Repair(link.Key).GetAwaiter().GetResult();
                    var probe = new UdpDnsProbe(TimeSpan.FromSeconds(2));
                    using var preflight = new CancellationTokenSource(TimeSpan.FromSeconds(9));
                    bool ipv4Only = args[4] == "apply4" || provider.V6.Length == 0;
                    async System.Threading.Tasks.Task<bool> CheckEndpoint(System.Net.IPAddress address, System.Net.IPAddress source)
                    {
                        for (int attempt = 0; attempt < 2; attempt++)
                            if ((await probe.Query(address, source, "example.com", false, preflight.Token)).Status == QueryStatus.Success)
                                return true;
                        return false;
                    }
                    var probes = link.Endpoints(provider).Where(pair => !ipv4Only || pair.Destination.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        .Select(pair => CheckEndpoint(pair.Destination, pair.Source));
                    var responses = System.Threading.Tasks.Task.WhenAll(probes).GetAwaiter().GetResult();
                    if (responses.Length == 0 || responses.Any(passed => !passed))
                        throw new IOException("The selected DNS pair did not respond reliably. Aven did not apply it.");
                    var fresh = Link.Read().SingleOrDefault(item => item.Id == id);
                    if (fresh is null || !fresh.Writable || fresh.Key != link.Key ||
                        (fresh.V4 is null) != (link.V4 is null) || (fresh.V6 is null) != (link.V6 is null))
                        throw new IOException("The intended connection changed during preflight.");
                    transaction.Apply(link.Key, original => fresh.For(provider, original, ipv4Only)).GetAwaiter().GetResult();
                }
                else return 2;
                return 0;
            }
            finally { configuration.ReleaseMutex(); }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Aven DNS · Configuration", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    internal static async System.Threading.Tasks.Task<bool> Change(Link link, Resolver? provider, bool ipv4Only = false)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory };
        foreach (string argument in new[] { "--configure", Sid, link.Id.ToString("N"), link.Key,
            provider is null ? "restore" : ipv4Only ? "apply4" : "apply", provider?.Id ?? "-" }) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info) ?? throw new IOException("Windows did not launch the DNS helper.");
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("Windows elevation was canceled. No DNS changes were made.");
        }
    }
}
