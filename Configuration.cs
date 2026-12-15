using System.Net;

namespace Nexus;
public sealed record DnsSettings(string[]? V4, string[]? V6)
{
    // Null preserves automatic DNS assignment. An empty static list is rejected.
    public void Validate()
    {
        static bool Valid(string[]? list, System.Net.Sockets.AddressFamily family) =>
            list is null || (list.Length is >= 1 and <= 16 && list.All(s =>
                IPAddress.TryParse(s, out var ip) && ip.AddressFamily == family && ip.ToString() == s &&
                !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)) &&
                list.Distinct().Count() == list.Length);
        if (!Valid(V4, System.Net.Sockets.AddressFamily.InterNetwork) ||
            !Valid(V6, System.Net.Sockets.AddressFamily.InterNetworkV6))
            throw new InvalidDataException("The adapter DNS list could not be validated.");
    }

    public bool Same(DnsSettings other) => Match(V4, other.V4) && Match(V6, other.V6);
    public static bool Match(string[]? left, string[]? right) => left is null ? right is null :
        right is not null && left.SequenceEqual(right);

    public bool CouldBeInterrupted(DnsSettings before, DnsSettings target) =>
        KnownFamily(V4, before.V4, target.V4) && KnownFamily(V6, before.V6, target.V6);
    private static bool KnownFamily(string[]? actual, string[]? before, string[]? target) =>
        Match(actual, before) || Match(actual, target);
}

public sealed record Journal(Guid Adapter, string Profile, DnsSettings Original, DnsSettings Applied,
    DnsSettings? Before, DnsSettings? Target, DateTimeOffset Changed)
{
    public bool Pending => Before is not null;
    public void Validate(Guid adapter)
    {
        if (Adapter != adapter || Profile.Length != 64 || Profile.Any(ch => !Uri.IsHexDigit(ch)) ||
            (Before is null) != (Target is null)) throw new InvalidDataException("Invalid recovery journal.");
        Original.Validate();
        Applied.Validate();
        Before?.Validate();
        Target?.Validate();
    }
}

public interface IAdapterDns
{
    DnsSettings Read();
    Task Write(DnsSettings settings);
    Task Verify(DnsSettings settings);
}

public sealed class DnsConnectivityException(string message) : IOException(message);

public sealed class DnsTransaction(IAdapterDns adapter, Guid id, string path)
{
    private Journal? Load()
    {
        var journal = LocalStore.Read<Journal>(path);
        journal?.Validate(id);
        return journal;
    }

    public Journal? Recoverable => Load();

    public Task Apply(string profile, DnsSettings target) => Apply(profile, _ => target);

    public async Task Apply(string profile, Func<DnsSettings, DnsSettings> makeTarget)
    {
        var old = await Reconcile(profile);
        var before = adapter.Read();
        if (old is not null && !before.Same(old.Applied)) throw ExternalChange();
        var target = makeTarget(before);
        target.Validate();
        if (before.Same(target)) return;
        var pending = new Journal(id, profile, old?.Original ?? before, old?.Applied ?? before, before, target,
            old?.Changed ?? DateTimeOffset.MinValue);
        pending.Validate(id);
        LocalStore.Write(path, pending);
        try
        {
            await WriteAndCheck(target);
            try { await adapter.Verify(target); }
            catch (DnsConnectivityException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                if (!adapter.Read().Same(target)) throw ExternalChange();
                await adapter.Verify(target);
            }
            LocalStore.Write(path, pending with { Applied = target, Before = null, Target = null, Changed = DateTimeOffset.UtcNow });
        }
        catch (Exception error)
        {
            try
            {
                await RecoverKnownState(before, target);
                if (old is null) File.Delete(path);
                else LocalStore.Write(path, old);
            }
            catch (Exception recovery)
            {
                throw new AggregateException("Aven kept the recovery record. Reconnect this adapter and retry, or review the DNS settings Windows currently uses.", error, recovery);
            }
            throw new InvalidOperationException("The DNS change didn’t pass verification. Aven restored the previous settings. " + error.Message, error);
        }
    }

    public async Task Repair(string profile) => await Reconcile(profile);

    private async Task<Journal?> Reconcile(string profile)
    {
        var journal = Load();
        if (journal is null) return null;
        var current = adapter.Read();
        if (current.Same(journal.Original))
        {
            Archive();
            return null;
        }
        if (journal.Profile != profile)
            throw new InvalidOperationException("This recovery record belongs to a different connection. Reconnect to that network or use Restore DNS after checking the adapter.");
        if (!journal.Pending)
        {
            if (!current.Same(journal.Applied)) throw ExternalChange();
            return journal;
        }

        await RecoverKnownState(journal.Before!, journal.Target!);
        if (journal.Before!.Same(journal.Original))
        {
            Archive();
            return null;
        }
        var settled = journal with { Applied = journal.Before!, Before = null, Target = null };
        LocalStore.Write(path, settled);
        return settled;
    }

    private void Archive()
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var archive = Path.Combine(directory, "archive");
        Directory.CreateDirectory(archive);
        File.Move(path, Path.Combine(archive, $"{id:N}-{Guid.NewGuid():N}.json"));
    }

    private async Task RecoverKnownState(DnsSettings goal, DnsSettings attempted)
    {
        var current = adapter.Read();
        if (current.Same(goal)) return;
        if (!current.CouldBeInterrupted(goal, attempted)) throw ExternalChange();
        await WriteAndCheck(goal);
    }

    private static InvalidOperationException ExternalChange() =>
        new("Windows is using DNS settings Aven doesn’t recognize. Aven will leave those settings alone. Review your Windows DNS configuration before retrying.");

    public async Task Restore()
    {
        var journal = Load() ?? throw new InvalidOperationException("This adapter has no saved original settings.");
        var current = adapter.Read();
        if (current.Same(journal.Original))
        {
            Archive();
            return;
        }
        var goal = journal.Pending ? journal.Before! : journal.Original;
        if (!journal.Pending && !current.Same(journal.Applied))
            throw new InvalidOperationException("DNS was changed outside Aven. Original settings remain saved for review.");
        if (journal.Pending && !current.CouldBeInterrupted(journal.Before!, journal.Target!))
            throw new InvalidOperationException("DNS was changed outside Aven. Recovery journal remains saved for review.");
        LocalStore.Write(path, journal.Pending ? journal : journal with { Before = goal, Target = current });
        await WriteAndCheck(goal);
        if (!journal.Pending || goal.Same(journal.Original)) File.Delete(path);
        else LocalStore.Write(path, journal with { Applied = goal, Before = null, Target = null });
    }

    private async Task WriteAndCheck(DnsSettings settings)
    {
        await adapter.Write(settings);
        if (!adapter.Read().Same(settings)) throw new IOException("Windows did not retain the requested DNS settings.");
    }
}
