using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nexus;
internal sealed record Link(Guid Id, string Name, string Key, Guid Network, bool Connected, IPAddress? V4,
    IPAddress? V6, IPAddress? Gateway, IPAddress[] Dns, bool Writable)
{
    public string Label => Name + (Connected ? "" : " (disconnected)");
    public Resolver? Provider => Dns.Length == 0 ? null : Resolver.Catalog.FirstOrDefault(r =>
        Dns.All(ip => r.V4.Contains(ip) || r.V6.Contains(ip)));
    public Resolver? V4Provider
    {
        get
        {
            var addresses = Dns.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork).ToArray();
            return addresses.Length == 0 ? null : Resolver.Catalog.FirstOrDefault(r => addresses.All(r.V4.Contains));
        }
    }

    public IPAddress? Source(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork ? V4 :
        address.IsIPv6LinkLocal ? LinkLocalSource() : V6;

    private IPAddress? LinkLocalSource() => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => Guid.TryParse(n.Id, out var id) && id == Id)?.GetIPProperties().UnicastAddresses
        .Select(item => item.Address).FirstOrDefault(ip => ip.IsIPv6LinkLocal);

    public (IPAddress Destination, IPAddress Source)[] Endpoints(Resolver? provider) =>
        (provider is null ? Dns.AsEnumerable() : provider.V4.Concat(provider.V6))
        .Select(address => (Address: address, Source: Source(address))).Where(item => item.Source is not null)
        .Select(item => (item.Address, item.Source!)).ToArray();

    public static Link[] Read()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var networks = NetworkIds();
        int activeRoutes = interfaces.Count(n => n.OperationalStatus == OperationalStatus.Up &&
            n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)));
        bool vpn = interfaces.Any(n => n.OperationalStatus == OperationalStatus.Up &&
            (n.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel));
        using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient");
        // Smart multi-homed resolution controls query routing. It does not set the adapter resolver list.
        bool managed = policy is not null && (policy.SubKeyCount != 0 ||
            policy.GetValueNames().Any(name => !string.Equals(name, "DisableSmartNameResolution", StringComparison.OrdinalIgnoreCase)));
        return interfaces.Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
            or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT)
            .Where(n => Guid.TryParse(n.Id, out _))
            .Select(n =>
            {
                Guid id = Guid.Parse(n.Id);
                networks.TryGetValue(id, out Guid network);
                var props = n.GetIPProperties();
                var addresses = props.UnicastAddresses.Where(item => item.DuplicateAddressDetectionState is
                    DuplicateAddressDetectionState.Preferred or DuplicateAddressDetectionState.Deprecated).Select(item => item.Address).ToArray();
                var gateways = props.GatewayAddresses.Select(g => g.Address).Where(ip =>
                    !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)).ToArray();
                var v4 = gateways.Any(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                    ? addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !ip.ToString().StartsWith("169.254.")) : null;
                var v6 = gateways.Any(ip => ip.AddressFamily == AddressFamily.InterNetworkV6)
                    ? addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetworkV6 &&
                        !ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast && !ip.IsIPv6SiteLocal) : null;
                bool connected = n.OperationalStatus == OperationalStatus.Up && (v4 is not null || v6 is not null);
                string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{id:N}/{network:N}")));
                bool writable = connected && activeRoutes == 1 && !vpn && !managed && network != Guid.Empty;
                return new Link(id, n.Name, key, network, connected, v4, v6, gateways.FirstOrDefault(),
                    props.DnsAddresses.Where(ip => !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)).ToArray(), writable);
            }).OrderByDescending(link => link.Connected).ThenBy(link => link.Name).ToArray();
    }

    private static Dictionary<Guid, Guid> NetworkIds()
    {
        var result = new Dictionary<Guid, Guid>();
        var ambiguous = new HashSet<Guid>();
        object? manager = null;
        INetworkConnections? connections = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!;
            connections = ((INetworkList)manager).GetNetworkConnections();
            while (true)
            {
                int status = connections.Next(1, out var connection, out uint fetched);
                Marshal.ThrowExceptionForHR(status);
                if (fetched == 0) break;
                try
                {
                    if (connection.Connectivity() == 0 || connection.DomainType() != 0) continue;
                    connection.Adapter(out Guid adapter);
                    var network = connection.Network();
                    try
                    {
                        network.Id(out Guid id);
                        if (!result.TryAdd(adapter, id) && result[adapter] != id) ambiguous.Add(adapter);
                    }
                    finally { Marshal.ReleaseComObject(network); }
                }
                finally { Marshal.ReleaseComObject(connection); }
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException)
        {
            result.Clear();
        }
        finally
        {
            if (connections is not null) Marshal.ReleaseComObject(connections);
            if (manager is not null) Marshal.ReleaseComObject(manager);
        }
        foreach (Guid adapter in ambiguous) result.Remove(adapter);
        return result;
    }

    // The unused members preserve the native dual-interface vtable order.
    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkList
    {
        void ReservedNetworks();
        void ReservedNetwork();
        INetworkConnections GetNetworkConnections();
    }

    [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnections
    {
        void ReservedNewEnum();
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out INetworkConnection connection, out uint fetched);
    }

    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        INetworkProfile Network();
        void ReservedInternet();
        void ReservedConnected();
        int Connectivity();
        void ReservedConnectionId();
        void Adapter(out Guid adapter);
        int DomainType();
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkProfile
    {
        void ReservedGetName();
        void ReservedSetName();
        void ReservedGetDescription();
        void ReservedSetDescription();
        void Id(out Guid id);
    }


    public DnsSettings For(Resolver provider, DnsSettings original, bool ipv4Only = false) => new(
        V4 is null ? original.V4 : provider.V4.Select(ip => ip.ToString()).ToArray(),
        ipv4Only || V6 is null ? original.V6 : provider.V6.Select(ip => ip.ToString()).ToArray());
}

internal sealed class WinAdapter(Guid id, string? expectedProfile, bool ipv4Only = false, bool guardConnection = false) : IAdapterDns
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSettings
    {
        public uint Version;
        public ulong Flags;
        public IntPtr Domain, NameServer, SearchList;
        public uint Registration, RegisterName, Llmnr, QueryName;
        public IntPtr ProfileNameServer;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint SetInterfaceDnsSettings(Guid id, in NativeSettings settings);

    public DnsSettings Read()
    {
        RequireAdapter();
        var settings = new DnsSettings(ReadFamily("Tcpip"), ReadFamily("Tcpip6"));
        settings.Validate();
        return settings;
    }

    private string[]? ReadFamily(string service)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}\Parameters\Interfaces\{id:B}");
        if (key is null && service == "Tcpip") throw new IOException("Windows did not expose this adapter's DNS configuration.");
        object? value = key?.GetValue("NameServer");
        return value switch
        {
            null => null,
            string text when string.IsNullOrWhiteSpace(text) => null,
            string text => text.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => IPAddress.Parse(s).ToString()).ToArray(),
            string[] list when list.Length == 0 => null,
            string[] list => list.Select(s => IPAddress.Parse(s).ToString()).ToArray(),
            _ => throw new IOException("Unexpected Windows DNS configuration format.")
        };
    }

    private Link RequireAdapter() => Link.Read().SingleOrDefault(link => link.Id == id)
        ?? throw new IOException("The intended adapter is missing.");

    public Task Write(DnsSettings desired)
    {
        desired.Validate();
        var current = Read();
        if (!DnsSettings.Match(current.V4, desired.V4)) WriteFamily(desired.V4, ipv6: false);
        if (!DnsSettings.Match(current.V6, desired.V6)) WriteFamily(desired.V6, ipv6: true);
        return Task.CompletedTask;
    }

    private void WriteFamily(string[]? addresses, bool ipv6)
    {
        var link = RequireAdapter();
        // Rollback may finish on the same disconnected adapter, but automatic recovery must not cross active networks.
        if (guardConnection && link.Connected && link.Key != expectedProfile)
            throw new IOException("The adapter moved to a different connection during the DNS change.");
        if (addresses is null)
        {
            ResetAutomatic(link, ipv6);
            return;
        }
        var settings = new NativeSettings { Version = 1, Flags = ipv6 ? 3UL : 2UL,
            NameServer = Marshal.StringToCoTaskMemUni(string.Join(',', addresses)) };
        try
        {
            uint code = SetInterfaceDnsSettings(id, in settings);
            if (code != 0) throw new Win32Exception((int)code);
        }
        finally { Marshal.FreeCoTaskMem(settings.NameServer); }
    }

    private static void ResetAutomatic(Link link, bool ipv6)
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces().Single(n => Guid.TryParse(n.Id, out var id) && id == link.Id);
        var properties = adapter.GetIPProperties();
        int? index = ipv6 ? properties.GetIPv6Properties()?.Index : properties.GetIPv4Properties()?.Index;
        if (index is null or <= 0) throw new IOException("Windows could not resolve the adapter index for DNS restoration.");
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "interface", ipv6 ? "ipv6" : "ipv4", "set", "dnsservers", $"name={index}", "source=dhcp" })
            command.ArgumentList.Add(argument);
        using var process = Process.Start(command) ?? throw new IOException("Unable to launch Windows DNS restoration.");
        if (!process.WaitForExit(12_000))
        {
            process.Kill();
            throw new TimeoutException("Windows DNS restoration timed out.");
        }
        if (process.ExitCode != 0) throw new IOException($"Windows DNS restoration returned code {process.ExitCode}.");
    }

    public async Task Verify(DnsSettings settings)
    {
        var probe = new UdpDnsProbe(TimeSpan.FromSeconds(2));
        var link = RequireAdapter();
        if (!link.Writable || link.Key != expectedProfile) throw new IOException("Connection changed during DNS verification.");
        var expected = (settings.V4 ?? []).Concat(ipv4Only ? [] : settings.V6 ?? []).Select(IPAddress.Parse)
            .Where(ip => link.Source(ip) is not null).ToArray();
        for (int attempt = 0; attempt < 5 && expected.Any(ip => !RequireAdapter().Dns.Contains(ip)); attempt++)
            await Task.Delay(250);
        if (expected.Length == 0 || expected.Any(ip => !RequireAdapter().Dns.Contains(ip)))
            throw new IOException("Windows did not expose the expected active resolver addresses.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var results = await Task.WhenAll(expected.Select(ip => probe.Query(ip, link.Source(ip)!, "example.com", false, timeout.Token)));
        if (results.Any(result => result.Status != QueryStatus.Success)) throw new DnsConnectivityException("A configured DNS server did not answer the verification query.");
        if (!await CheckHttps(ipv4Only ? link with { V6 = null } : link, timeout.Token)) throw new DnsConnectivityException("The web connection check did not succeed.");
        var final = RequireAdapter();
        if (final.Key != expectedProfile || !final.Writable) throw new IOException("Connection changed during DNS verification.");
    }

    internal static async Task<bool> CheckHttps(Link link, CancellationToken token)
    {
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false,
            ConnectCallback = async (context, cancellation) =>
            {
                var targets = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellation);
                foreach (var ip in targets)
                {
                    if (link.Source(ip) is not { } source) continue;
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        socket.Bind(new IPEndPoint(source, 0));
                        await socket.ConnectAsync(ip, context.DnsEndPoint.Port, cancellation);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }
                throw new IOException("Could not connect through the selected interface.");
            } };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        using var request = new HttpRequestMessage(HttpMethod.Head, "https://example.com/");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }
}
