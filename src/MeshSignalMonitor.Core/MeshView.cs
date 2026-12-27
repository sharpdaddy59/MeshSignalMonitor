using System.Collections.Concurrent;

namespace MeshSignalMonitor;

public enum Health { Learning, Normal, Fading, Quiet, Unclear }

public sealed record RouterView(
    string Id, string Name, Health Health, string Reason,
    IReadOnlyList<Reception> Receptions, int ShortIdPackets)
{
    public const int RecentCount = 10;

    public Reception Last => Receptions[^1];
    public double RecentSnr { get; } = MeshView.Median(Receptions.TakeLast(RecentCount).Select(r => r.Snr));
}

/// <summary>What a snapshot means: routers identified, judged against their own past, and the state of the air.</summary>
public sealed class MeshView
{
    private const int EnoughPackets = 30;
    private const double FadeDb = 4;
    private const double MissedPackets = 8;

    private readonly Dictionary<string, string> _longIds;
    private readonly ConcurrentDictionary<string, string> _names = []; // filled by every open page at once

    public Snapshot Data { get; }
    public DateTimeOffset Now { get; }
    public IReadOnlyList<RouterView> Routers { get; }

    /// <summary>Packets per hour of listening, over everything recorded.</summary>
    public double TypicalPerHour { get; }

    public MeshView(Snapshot data, DateTimeOffset now)
    {
        Data = data;
        Now = now;
        _longIds = LongIds(data.Receptions.Select(r => r.RouterId).OfType<string>().ToHashSet());

        var hours = ListeningTime(DateTimeOffset.MinValue, now).TotalHours;
        TypicalPerHour = hours > 0 ? data.Receptions.Count / hours : 0;

        Routers = data.Receptions
            .Select((r, index) => (Reception: r, Index: index))
            .Where(x => x.Reception.RouterId is not null)
            .GroupBy(x => Resolve(x.Reception.RouterId!))
            .Select(g => Judge(g.Key, g.Select(x => x.Reception).ToList(), g.First().Index, g.Last().Index))
            .ToList();
    }

    /// <summary>
    /// Packets may carry 1, 2 or 3 bytes of a router's key. A short ID is taken to be the longer one
    /// when exactly one router we hear fits it. Otherwise it stays as it is.
    /// </summary>
    private static Dictionary<string, string> LongIds(HashSet<string> heard)
    {
        var result = new Dictionary<string, string>();
        foreach (var id in heard)
        {
            var longer = heard.Where(h => h.Length > id.Length && h.StartsWith(id, StringComparison.Ordinal)).ToList();
            longer.RemoveAll(h => longer.Any(o => o.Length > h.Length && o.StartsWith(h, StringComparison.Ordinal)));
            if (longer.Count == 1) result[id] = longer[0];
        }
        return result;
    }

    public string Resolve(string id) => _longIds.GetValueOrDefault(id, id);

    /// <summary>The router's name, or its ID when unknown or shared by several.</summary>
    public string NameOf(string id)
    {
        id = Resolve(id);
        if (_names.TryGetValue(id, out var known)) return known;
        var names = Candidates(id);
        return _names[id] = names.Count == 1 ? names[0] : id;
    }

    private List<string> Candidates(string id) => Data.Nodes
        .Where(n => n.Type is NodeType.Repeater or NodeType.Room && n.PublicKey.StartsWith(id, StringComparison.Ordinal))
        .Select(n => n.Name).Order(StringComparer.Ordinal).ToList();

    private RouterView Judge(string id, List<Reception> heard, int first, int last)
    {
        var shortIds = heard.Count(r => r.RouterId!.Length < id.Length);
        RouterView View(Health health, string reason) => new(id, NameOf(id), health, reason, heard, shortIds);

        if (id.Length == 2 && Candidates(id) is { Count: > 1 } names)
            return View(Health.Unclear, $"These packets carried only the short ID {id}, which fits {string.Join(", ", names)}.");

        if (heard.Count < EnoughPackets)
            return View(Health.Learning, $"Heard {heard.Count} of the {EnoughPackets} packets needed to know what is normal for it.");

        // Judged by what else arrived in the meantime, so a silent mesh does not make every router look dead.
        var share = heard.Count / (double)(last - first + 1);
        var expected = share * (Data.Receptions.Count - 1 - last);
        if (expected >= MissedPackets)
            return View(Health.Quiet, $"About {expected:0} packets would normally have come from it since it was last heard.");

        var usual = Median(heard.SkipLast(RouterView.RecentCount).Select(r => r.Snr));
        var recent = Median(heard.TakeLast(RouterView.RecentCount).Select(r => r.Snr));
        return usual - recent >= FadeDb
            ? View(Health.Fading, $"Its last {RouterView.RecentCount} packets are {usual - recent:0.0} dB weaker than usual.")
            : View(Health.Normal, $"Signal is within {FadeDb:0} dB of its usual {usual:0.0} dB, or better.");
    }

    public TimeSpan ListeningTime(DateTimeOffset from, DateTimeOffset to) =>
        Data.Listening.Aggregate(TimeSpan.Zero, (sum, l) => sum + l.Overlap(from, to));

    /// <summary>Hours listened in each hour of the day.</summary>
    public double[] ListeningByHour()
    {
        var hours = new double[24];
        foreach (var period in Data.Listening)
            for (var t = period.Start; t < period.End;)
            {
                var next = t.AddHours(1).AddMinutes(-t.Minute).AddSeconds(-t.Second).AddMilliseconds(-t.Millisecond);
                if (next > period.End) next = period.End;
                hours[t.Hour] += (next - t).TotalHours;
                if (next <= t) break;
                t = next;
            }
        return hours;
    }

    /// <summary>
    /// Who passed packets to this router: the name of the hop before it, or null for the original sender.
    /// Grouped by name, since one router can appear under IDs of different lengths.
    /// </summary>
    public IReadOnlyList<(string? Name, int Count)> Feeders(RouterView router) => router.Receptions
        .Where(r => r.Packet.Hops > 0)
        .Select(r => r.Packet.PathIds() is { Count: > 1 } path ? NameOf(path[^2]) : null)
        .GroupBy(name => name ?? "")
        .Select(g => (g.Key.Length == 0 ? null : g.Key, g.Count()))
        .OrderByDescending(f => f.Item2)
        .ToList();

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return 0;
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
