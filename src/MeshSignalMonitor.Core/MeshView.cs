namespace MeshSignalMonitor;

public enum Health { Learning, Normal, Fading, Quiet, Unclear }

public sealed record RouterView(
    string Id, string Name, Health Health, string Reason,
    IReadOnlyList<Reception> Receptions, int ShortIdPackets)
{
    public const int RecentCount = 10;

    public Reception Last => Receptions[^1];
    public double RecentSnr { get; } = MeshView.Median(Receptions.TakeLast(RecentCount).Select(r => r.Snr));

    /// <summary>The typical packet over everything heard from it.</summary>
    public double TypicalSnr => _typical ??= MeshView.Median(Receptions.Select(r => r.Snr));
    private double? _typical;
}

/// <summary>What a snapshot means: routers identified, judged against their own past, and the state of the air.</summary>
public sealed class MeshView
{
    private const int EnoughPackets = 30;
    private const double FadeDb = 4;
    private const double MissedPackets = 8;
    private const double FastestLimit = -7.5; // what LoRa can make out at spreading factor 7; slower settings reach lower
    private const double ComfortableDb = 20;

    private readonly RouterNames _names;
    private readonly DateTimeOffset _judgedSince;

    public Snapshot Data { get; }
    public DateTimeOffset Now { get; }
    public IReadOnlyList<RouterView> Routers { get; }

    /// <summary>Packets per hour of listening, over everything recorded.</summary>
    public double TypicalPerHour { get; }

    /// <summary>The weakest signal received, in dB, which is about as weak as this radio can make out.
    /// Until something weaker has been heard, the limit of the fastest common setting.</summary>
    public double Floor { get; }

    /// <summary>How far a signal is above <see cref="Floor"/>, from 0 to 1, where 1 is a comfortable 20 dB or more.</summary>
    public double Margin(double snr) => Math.Clamp((snr - Floor) / ComfortableDb, 0, 1);

    /// <param name="names">Shared by several radios, so that a router is the same one for all of them.</param>
    /// <param name="judgedSince">
    /// When the radio or its surroundings last changed. Routers are judged by what was heard since,
    /// because what is normal for them may no longer be the same.
    /// </param>
    public MeshView(Snapshot data, DateTimeOffset now, RouterNames? names = null, DateTimeOffset judgedSince = default)
    {
        Data = data;
        Now = now;
        _names = names ?? new RouterNames(data);
        _judgedSince = judgedSince;

        var hours = ListeningTime(DateTimeOffset.MinValue, now).TotalHours;
        TypicalPerHour = hours > 0 ? data.Receptions.Count / hours : 0;
        Floor = data.Receptions.Select(r => r.Snr).Append(FastestLimit).Min();

        Routers = data.Receptions
            .Select((r, index) => (Reception: r, Index: index))
            .Where(x => x.Reception.RouterId is not null)
            .GroupBy(x => Resolve(x.Reception.RouterId!))
            .Select(g => Judge(g.Key, g.Select(x => x.Reception).ToList(),
                g.Where(x => x.Reception.Time >= judgedSince).Select(x => x.Index).ToList()))
            .ToList();
    }

    /// <summary>The same radio over part of the time only, with routers known by the same IDs and names.</summary>
    public MeshView Within(DateTimeOffset from, DateTimeOffset to) => new(Data.Within(from, to), to < Now ? to : Now, _names);

    public string Resolve(string id) => _names.Resolve(id);
    public string NameOf(string id) => _names.NameOf(id);
    public string Describe(string id) => _names.Describe(id);

    /// <param name="judged">Where in the list of everything received its packets are, as far as they count for its health.</param>
    private RouterView Judge(string id, List<Reception> all, List<int> judged)
    {
        var shortIds = all.Count(r => r.RouterId!.Length < id.Length);
        RouterView View(Health health, string reason) => new(id, NameOf(id), health, reason, all, shortIds);

        if (id.Length == 2 && _names.Candidates(id) is { Count: > 1 } names)
            return View(Health.Unclear, $"These packets carried only the short ID {id}, which fits {string.Join(", ", names)}.");

        if (judged.Count < EnoughPackets)
            return View(Health.Learning, $"Heard {judged.Count} of the {EnoughPackets} packets needed to know what is normal for it"
                + (_judgedSince == default ? "." : $", counting from the marker at {_judgedSince.ToLocalTime():ddd HH:mm}."));

        // Judged by what else arrived in the meantime, so a silent mesh does not make every router look dead.
        var share = judged.Count / (double)(judged[^1] - judged[0] + 1);
        var expected = share * (Data.Receptions.Count - 1 - judged[^1]);
        if (expected >= MissedPackets)
            return View(Health.Quiet, $"About {expected:0} packets would normally have come from it since it was last heard.");

        var heard = judged.Select(i => Data.Receptions[i]).ToList();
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
