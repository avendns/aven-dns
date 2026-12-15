using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Nexus;
public sealed record Resolver(string Id, string Name, string Filter, IPAddress[] V4, IPAddress[] V6,
    string Protocols, string Docs, string Privacy)
{
    public const string IranPolicy = "Iran · Selective DNS routing";
    public bool IsIranian => Filter == IranPolicy;
    public string FilteringDescription => Id switch
    {
        "cloudflare" or "google" or "quad9-unfiltered" => "No advertised malware, adult-content, or ad category blocking on this resolver.",
        "cloudflare-security" or "quad9" or "clean-security" => "Blocks domains the provider classifies as malware or phishing. Ads and adult sites aren't general blocking categories.",
        "cloudflare-family" => "Blocks known malware and phishing domains and domains classified as adult content. General advertising is outside this policy.",
        "clean-family" => "Blocks known threats and adult sites, enforces supported SafeSearch options, and can restrict VPN, proxy and mixed-content domains.",
        "shecan" => "Routes selected domains through Shecan. The free tier has usage limits. Shecan reports temporarily logging technical data, including IP addresses and query timing.",
        "begzar" => "Routes selected domains through Begzar. Its public setup page does not specify a DNS logging or content-blocking policy.",
        "adguard" => "Blocks known ads, trackers and malicious domains. Adult content blocking is a separate AdGuard service.",
        _ => "Provides phishing and security protection. Category filtering can depend on Cisco OpenDNS network settings."
    };

    public const string Verified = "2026-12-14";
    public static IReadOnlyList<Resolver> Catalog { get; } = Load();
    private static IReadOnlyList<Resolver> Load()
    {
        using var reader = new StreamReader(typeof(Resolver).Assembly.GetManifestResourceStream("Nexus.Core.resolvers.txt")!);
        var results = new List<Resolver>();
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('|');
            var v4 = Addresses(fields[3], AddressFamily.InterNetwork);
            var v6 = fields[4].Length == 0 ? [] : Addresses(fields[4], AddressFamily.InterNetworkV6);
            if (!IsHttps(fields[6]) || (fields[7].Length > 0 && !IsHttps(fields[7])))
                throw new InvalidDataException("Resolver documentation requires HTTPS.");
            results.Add(new(fields[0], fields[1], fields[2], v4, v6, fields[5], fields[6], fields[7]));
        }
        return results.AsReadOnly();
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https";

    private static IPAddress[] Addresses(string text, AddressFamily family)
    {
        var values = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(IPAddress.Parse).ToArray();
        if (values.Length != 2 || values.Distinct().Count() != 2 || values.Any(ip => ip.AddressFamily != family))
            throw new InvalidDataException("Resolver catalog contains an invalid address pair.");
        return values;
    }
}

public enum QueryStatus { Success, Timeout, Unreachable, Malformed, ResolutionFailure }
public sealed record QuerySample(QueryStatus Status, double Milliseconds, int EstimatedBytes, bool Repeat);

public static class DnsWire
{
    private static ushort Read(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    public static byte[] Query(string domain, ushort id)
    {
        using var data = new MemoryStream();
        data.Write(new byte[] { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        foreach (var label in domain.Split('.'))
        {
            if (label.Length is < 1 or > 63 || label.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-'))
                throw new ArgumentException("Invalid test name.", nameof(domain));
            data.WriteByte((byte)label.Length);
            data.Write(Encoding.ASCII.GetBytes(label));
        }
        data.Write(new byte[] { 0, 0, 1, 0, 1 });
        if (data.Length > 271) throw new ArgumentException("Test name exceeds DNS limits.", nameof(domain));
        return data.ToArray();
    }

    public static QueryStatus Validate(ReadOnlySpan<byte> packet, ushort id, string domain)
    {
        try
        {
            if (packet.Length < 12 || Read(packet, 0) != id || (Read(packet, 2) & 0xf800) != 0x8000 || Read(packet, 4) != 1)
                return QueryStatus.Malformed;
            int offset = 12;
            if (!Name(packet, ref offset).Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                Read(packet, offset) != 1 || Read(packet, offset + 2) != 1) return QueryStatus.Malformed;
            offset += 4;
            if ((Read(packet, 2) & 0x0200) != 0) return QueryStatus.ResolutionFailure;
            var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int answerCount = Read(packet, 6);
            int total = answerCount + Read(packet, 8) + Read(packet, 10);
            for (int i = 0; i < total; i++)
            {
                string owner = Name(packet, ref offset);
                int type = Read(packet, offset);
                int klass = Read(packet, offset + 2);
                int length = Read(packet, offset + 8);
                offset += 10;
                int end = offset + length;
                if (end > packet.Length) return QueryStatus.Malformed;
                if (i < answerCount && klass == 1 && type == 1)
                {
                    if (length != 4) return QueryStatus.Malformed;
                    if (packet.Slice(offset, 4).IndexOfAnyExcept((byte)0) >= 0) addresses.Add(owner);
                }
                if (i < answerCount && klass == 1 && type == 5)
                {
                    string alias = Name(packet, ref offset);
                    if (offset != end || !aliases.TryAdd(owner, alias)) return QueryStatus.Malformed;
                }
                offset = end;
            }
            if (offset != packet.Length) return QueryStatus.Malformed;
            if ((Read(packet, 2) & 0x020f) != 0) return QueryStatus.ResolutionFailure;
            for (int hops = 0; hops <= aliases.Count; hops++)
            {
                if (addresses.Contains(domain)) return QueryStatus.Success;
                if (!aliases.TryGetValue(domain, out var next)) return QueryStatus.ResolutionFailure;
                domain = next;
            }
            return QueryStatus.Malformed;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidDataException)
        {
            return QueryStatus.Malformed;
        }
    }

    private static string Name(ReadOnlySpan<byte> packet, ref int offset)
    {
        var name = new StringBuilder();
        int cursor = offset;
        bool compressed = false;
        while (true)
        {
            int label = packet[cursor++];
            if (label >= 192)
            {
                int target = ((label & 63) << 8) | packet[cursor++];
                if (target < 12 || target >= cursor - 2) throw new InvalidDataException();
                if (!compressed) offset = cursor;
                cursor = target;
                compressed = true;
                continue;
            }
            if (label == 0)
            {
                if (!compressed) offset = cursor;
                return name.ToString();
            }
            if (label > 63 || name.Length + label >= 254) throw new InvalidDataException();
            if (name.Length > 0) name.Append('.');
            foreach (byte value in packet.Slice(cursor, label))
            {
                if (!char.IsAsciiLetterOrDigit((char)value) && value != '-' && value != '_') throw new InvalidDataException();
                name.Append((char)value);
            }
            cursor += label;
        }
    }
}

public interface IDnsProbe
{
    Task<QuerySample> Query(IPAddress endpoint, IPAddress source, string name, bool repeat, CancellationToken cancellation);
}

public sealed class UdpDnsProbe(TimeSpan timeout, int port = 53) : IDnsProbe
{
    public const int RequestBudget = 2048;
    public async Task<QuerySample> Query(IPAddress endpoint, IPAddress source, string name, bool repeat, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        ushort id = (ushort)RandomNumberGenerator.GetInt32(65536);
        byte[] request = DnsWire.Query(name, id);
        byte[] response = new byte[1536];
        int bytes = 0;
        var elapsed = Stopwatch.StartNew();
        try
        {
            using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(source, 0));
            await socket.ConnectAsync(new IPEndPoint(endpoint, port), deadline.Token);
            bytes = request.Length + 48;
            await socket.SendAsync(request, SocketFlags.None, deadline.Token);
            int read = await socket.ReceiveAsync(response, SocketFlags.None, deadline.Token);
            bytes += read + 48;
            return new(DnsWire.Validate(response.AsSpan(0, read), id, name), elapsed.Elapsed.TotalMilliseconds, bytes, repeat);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new(QueryStatus.Timeout, elapsed.Elapsed.TotalMilliseconds, bytes, repeat);
        }
        catch (SocketException)
        {
            cancellation.ThrowIfCancellationRequested();
            return new(QueryStatus.Unreachable, elapsed.Elapsed.TotalMilliseconds, bytes, repeat);
        }
    }
}

public sealed class Benchmark(IDnsProbe probe)
{
    public static readonly string[] Names = ["example.com", "example.net", "example.org", "www.iana.org"];
    private readonly SemaphoreSlim concurrency = new(4);
    public async Task<Performance> Run(IEnumerable<(IPAddress Destination, IPAddress Source)> endpoints, CancellationToken token)
    {
        var slots = endpoints.ToArray();
        var tasks = slots.Select(async slot =>
        {
            var samples = new List<QuerySample>();
            await concurrency.WaitAsync(token);
            try
            {
                foreach (string name in Names)
                {
                    samples.Add(await probe.Query(slot.Destination, slot.Source, name, false, token));
                    samples.Add(await probe.Query(slot.Destination, slot.Source, name, true, token));
                }
            }
            finally { concurrency.Release(); }
            return samples;
        });
        return Performance.From((await Task.WhenAll(tasks)).SelectMany(samples => samples).ToArray());
    }
}
