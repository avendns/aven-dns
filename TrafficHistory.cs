using System;
using System.Collections.Generic;
using System.Linq;

namespace Nexus;

internal sealed record AppUsage(string App, long Down, long Up, long SessionBytes, PeerRate[] Peers)
{
    public string Download => TrafficHistory.Rate(Down);
    public string Upload => TrafficHistory.Rate(Up);
    public string Total => TrafficHistory.FormatBytes(SessionBytes);
}

internal sealed class TrafficHistory
{
    internal const int WindowSeconds = 10;
    private readonly Queue<TrafficSample> recent = new();
    private readonly Dictionary<string, AppTotals> totals = new(StringComparer.OrdinalIgnoreCase);
    private double seconds;

    private sealed class AppTotals
    {
        public long Bytes;
        public Dictionary<string, (long Received, long Sent)> Peers { get; } = new();
    }

    internal int EventsLost { get; private set; }
    internal long Bytes { get; private set; }
    internal bool HasSamples => recent.Count != 0;

    internal void Add(TrafficSample sample)
    {
        if (!double.IsFinite(sample.Seconds) || sample.Seconds <= 0) return;
        EventsLost = Math.Max(EventsLost, sample.EventsLost);
        recent.Enqueue(sample);
        seconds += sample.Seconds;
        while (recent.Count > 1 && seconds - recent.Peek().Seconds >= WindowSeconds)
            seconds -= recent.Dequeue().Seconds;

        foreach (var process in sample.Processes)
        {
            long bytes = process.Received + process.Sent;
            Bytes += bytes;
            if (!totals.TryGetValue(process.Program, out var app))
                totals.Add(process.Program, app = new AppTotals());
            app.Bytes += bytes;
            foreach (var peer in process.Peers)
            {
                if (!app.Peers.TryGetValue(peer.Endpoint, out var previous) && app.Peers.Count >= 64) continue;
                app.Peers[peer.Endpoint] = (previous.Received + peer.Received, previous.Sent + peer.Sent);
            }
        }
    }

    internal AppUsage[] Read()
    {
        if (!HasSamples) return [];
        var rates = new Dictionary<string, (double Down, double Up)>(StringComparer.OrdinalIgnoreCase);
        var window = Math.Min(seconds, WindowSeconds);
        double removed = seconds - window;
        foreach (var sample in recent)
        {
            // The oldest sample can straddle the averaging window.
            double weight = 1 - removed / sample.Seconds;
            removed = 0;
            foreach (var process in sample.Processes)
            {
                var old = rates.GetValueOrDefault(process.Program);
                rates[process.Program] = (old.Down + process.Received * weight, old.Up + process.Sent * weight);
            }
        }

        return totals.Select(item =>
        {
            var rate = rates.GetValueOrDefault(item.Key);
            var peers = item.Value.Peers.Select(peer => new PeerRate(peer.Key, peer.Value.Received, peer.Value.Sent))
                .OrderByDescending(peer => peer.Received + peer.Sent).ThenBy(peer => peer.Endpoint).Take(8).ToArray();
            return new AppUsage(item.Key, (long)(rate.Down / window), (long)(rate.Up / window), item.Value.Bytes, peers);
        }).ToArray();
    }

    internal static string FormatBytes(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000d:0.00} GB" :
        bytes >= 1_000_000 ? $"{bytes / 1_000_000d:0.00} MB" :
        bytes >= 1_000 ? $"{bytes / 1_000d:0.0} KB" : $"{bytes} B";

    internal static string Rate(long bytes) => FormatBytes(bytes) + "/s";
}
