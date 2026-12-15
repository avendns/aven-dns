namespace Nexus;
public sealed record Performance(int Count, int Successes, int Timeouts, int Failures, double? Median,
    double? Average, double? P95, double? Deviation, double? FirstMedian, double? RepeatMedian, int Bytes)
{
    public double Reliability => Count == 0 ? 0 : (double)Successes / Count;
    public double Score => Successes == 0 ? 0 : (Reliability == 1 ? 96 : 95 * Reliability * Reliability) + 4 * Reliability /
        (1 + (Median!.Value + P95!.Value + Deviation!.Value) / 600);
    public string Explanation => Successes == 0 ? $"No valid answers in {Count} attempts · {Timeouts} timeouts · {Failures} other failures" :
        $"{Successes}/{Count} valid ({Reliability:P0}) · {Timeouts} timeouts · {Failures} other failures · " +
        $"median {Median:F1} ms · mean {Average:F1} ms · p95 {P95:F1} ms · σ {Deviation:F1} ms · score {Score:F1}/100";

    public static Performance From(IReadOnlyCollection<QuerySample> samples)
    {
        var valid = samples.Where(s => s.Status == QueryStatus.Success).ToArray();
        var times = valid.Select(s => s.Milliseconds).Order().ToArray();
        double? mean = times.Length == 0 ? null : times.Average();
        double? deviation = mean is null ? null : Math.Sqrt(times.Select(value => Math.Pow(value - mean.Value, 2)).Average());
        int timeouts = samples.Count(s => s.Status == QueryStatus.Timeout);
        return new(samples.Count, valid.Length, timeouts, samples.Count - valid.Length - timeouts,
            MedianOf(times), mean, times.Length == 0 ? null : times[(int)Math.Ceiling(times.Length * .95) - 1],
            deviation, MedianOf(valid.Where(s => !s.Repeat).Select(s => s.Milliseconds).Order().ToArray()),
            MedianOf(valid.Where(s => s.Repeat).Select(s => s.Milliseconds).Order().ToArray()), samples.Sum(s => s.EstimatedBytes));
    }

    private static double? MedianOf(double[] sorted) => sorted.Length == 0 ? null :
        (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
}

public enum OperatingMode { MonitorOnly, Manual, Automatic }
public sealed record Preferences(OperatingMode Mode = OperatingMode.MonitorOnly, int IntervalSeconds = 60,
    int GamingSeconds = 180, int HourlyBytes = 750_000, int CooldownMinutes = 30, int ImprovementPercent = 20,
    bool OfferApply = false, string Preferred = "")
{
    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || IntervalSeconds is < 15 or > 900 || GamingSeconds is < 60 or > 1800 ||
            HourlyBytes is < 16_384 or > 950_000 || CooldownMinutes is < 15 or > 1440 ||
            ImprovementPercent is < 15 or > 90 ||
            (Preferred != "" && !Resolver.Catalog.Any(r => r.Id == Preferred)))
            throw new InvalidDataException("Choose settings within the displayed ranges.");
    }
}

public sealed class RollingBudget
{
    private readonly Queue<(DateTimeOffset At, int Bytes)> entries = new();
    private int used;
    public int Used(DateTimeOffset now)
    {
        lock (entries) { Expire(now); return used; }
    }
    public bool Reserve(DateTimeOffset now, int limit, int bytes)
    {
        lock (entries)
        {
            Expire(now);
            if (bytes <= 0 || bytes > limit - used) return false;
            entries.Enqueue((now, bytes));
            used += bytes;
            return true;
        }
    }
    private void Expire(DateTimeOffset now)
    {
        while (entries.TryPeek(out var entry) && now - entry.At >= TimeSpan.FromHours(1))
        {
            entries.Dequeue();
            used -= entry.Bytes;
        }
    }
}

public static class MonitoringPolicy
{
    public static TimeSpan Interval(Preferences prefs, bool gaming, int successes) => TimeSpan.FromSeconds(gaming
        ? prefs.GamingSeconds : successes < 0 ? Math.Max(30, prefs.IntervalSeconds / 2)
        : Math.Min(1800, prefs.IntervalSeconds * (successes >= 6 ? 3 : successes >= 3 ? 2 : 1)));

    public static Resolver[] Candidates(IEnumerable<Resolver> available, int count, Random? random = null)
    {
        var candidates = available.DistinctBy(r => r.Id).ToArray();
        (random ?? Random.Shared).Shuffle(candidates);
        return candidates.Take(count).ToArray();
    }

    public static bool Better(Performance candidate, Performance baseline, Preferences prefs) =>
        candidate.Count >= 16 && baseline.Count >= 16 && candidate.Reliability == 1 &&
        (candidate.Reliability > baseline.Reliability ||
        (candidate.Median!.Value <= baseline.Median!.Value * (1 - prefs.ImprovementPercent / 100.0) &&
            candidate.P95 <= baseline.P95 && candidate.Deviation <= baseline.Deviation + 3));
}

public sealed class SwitchPolicy
{
    private string? previous;
    private int streak;
    public bool Observe(string? better, DateTimeOffset now, DateTimeOffset lastChange, Preferences preferences)
    {
        if (better is null || now - lastChange < TimeSpan.FromMinutes(preferences.CooldownMinutes))
        {
            previous = null;
            streak = 0;
            return false;
        }
        streak = previous == better ? streak + 1 : 1;
        previous = better;
        return streak >= 2;
    }
}

public static class LocalStore
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = true };
    public static T? Read<T>(string path) where T : class =>
        File.Exists(path) ? System.Text.Json.JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("Local data is empty.") : null;

    public static void Write<T>(string path, T value)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                System.Text.Json.JsonSerializer.Serialize(stream, value, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}


public static class OptimizationPolicy
{
    public static bool PassedRound(Performance result) => result.Count == 16 && result.Successes == 16 &&
        result.Median is { } median && result.P95 is { } p95 &&
        p95 <= Math.Max(250, median * 2.5) && p95 - median <= Math.Max(65, median * 1.5);

    public static bool Stable(Performance first, Performance second) =>
        PassedRound(first) && PassedRound(second) &&
        Math.Abs(first.Median!.Value - second.Median!.Value) <= Math.Max(35,
            Math.Min(first.Median.Value, second.Median.Value) * .75);

    public static double Rank(Performance first, Performance second) => Math.Min(first.Score, second.Score);
}
