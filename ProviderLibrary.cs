using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Nexus;

internal sealed record SavedProvider(string Id, string Name, string[] IPv4, string[] IPv6, string Description, string Icon)
{
    internal Resolver Resolver() => new(Id, Name, "Unknown filtering and privacy", IPv4.Select(IPAddress.Parse).ToArray(),
        IPv6.Select(IPAddress.Parse).ToArray(), "DNS · encryption unverified", "", "");
}

internal sealed record ProviderLibrary(int Version, SavedProvider[] Providers, string[] Favorites)
{
    internal static string FilePath => Path.Combine(Program.Data, "provider-library.json");
    internal static ProviderLibrary Empty => new(1, [], []);
    internal static ProviderLibrary Read(string path)
    {
        if (!File.Exists(path)) return Empty;
        var data = LocalStore.Read<ProviderLibrary>(path);
        if (data is null || data.Version != 1 || data.Providers is null || data.Favorites is null ||
            data.Providers.Length > 250 || data.Favorites.Length > 500)
            throw new InvalidDataException("This provider library has an unsupported format.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var accepted = new List<SavedProvider>();
        foreach (var item in data.Providers)
        {
            if (item?.Id is not string id || !id.StartsWith("custom-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(id[7..], "N", out _) || !ids.Add(id))
                throw new InvalidDataException("The provider library contains an invalid identifier.");
            accepted.Add(Validate(item.Id, item.Name, item.IPv4, item.IPv6, item.Description, item.Icon, accepted));
        }
        var allowed = Resolver.Catalog.Select(r => r.Id).Concat(accepted.Select(r => r.Id)).ToHashSet(StringComparer.Ordinal);
        return new(1, accepted.ToArray(), data.Favorites.Where(allowed.Contains).Distinct().ToArray());
    }

    internal static SavedProvider Validate(string id, string? name, IEnumerable<string>? v4, IEnumerable<string>? v6,
        string? description, string? icon, IEnumerable<SavedProvider> existing)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(char.IsControl))
            throw new InvalidDataException("Enter a provider name of 1–80 characters.");
        var ipv4 = Parse(v4, AddressFamily.InterNetwork, "IPv4");
        var ipv6 = Parse(v6, AddressFamily.InterNetworkV6, "IPv6");
        if (ipv4.Length == 0) throw new InvalidDataException("Enter a primary IPv4 address.");
        description = description?.Trim() ?? "";
        if (description.Length > 480) throw new InvalidDataException("Keep the description under 481 characters.");
        var addresses = ipv4.Concat(ipv6).ToHashSet(StringComparer.Ordinal);
        foreach (var other in Resolver.Catalog.Select(r => new { r.Id, r.Name, Addresses = r.V4.Concat(r.V6).Select(a => a.ToString()) })
            .Concat(existing.Select(r => new { r.Id, r.Name, Addresses = r.IPv4.Concat(r.IPv6) })))
        {
            if (other.Id == id) continue;
            if (name.Equals(other.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"A provider named {other.Name} already exists.");
            if (addresses.SetEquals(other.Addresses))
                throw new InvalidDataException($"These addresses already belong to {other.Name}.");
        }
        return new(id, name, ipv4, ipv6, description, icon is "Globe" or "Bolt" or "Network" ? icon : "Network");
    }

    internal static Resolver? Find(string id)
    {
        var builtIn = Resolver.Catalog.SingleOrDefault(r => r.Id == id);
        if (builtIn is not null) return builtIn;
        if (!id.StartsWith("custom-", StringComparison.Ordinal)) return null;
        return Read(FilePath).Providers.SingleOrDefault(r => r.Id == id)?.Resolver();
    }

    private static string[] Parse(IEnumerable<string>? input, AddressFamily family, string label)
    {
        var values = (input ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();
        if (values.Length > 2) throw new InvalidDataException($"Enter at most two {label} addresses.");
        var result = new List<string>();
        foreach (var value in values)
        {
            if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != family ||
                (family == AddressFamily.InterNetwork && value != address.ToString()) ||
                address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                address.Equals(IPAddress.Broadcast) || address.IsIPv6Multicast ||
                (family == AddressFamily.InterNetwork && address.GetAddressBytes()[0] is >= 224 and <= 239) ||
                (family == AddressFamily.InterNetworkV6 && (address.IsIPv4MappedToIPv6 || address.ScopeId != 0)))
                throw new InvalidDataException($"Invalid {label} DNS address: {value}");
            string canonical = address.ToString();
            if (result.Contains(canonical)) throw new InvalidDataException($"Enter different primary and secondary {label} addresses.");
            result.Add(canonical);
        }
        return result.ToArray();
    }
}
