namespace MeshSignalMonitor;

/// <summary>One radio's share of what all of them could have heard.</summary>
public sealed record HeardBy(string Radio, int Transmissions, int Packets, int OnlyHere, double? SharedSnr);

/// <param name="Together">How long all the radios were listening at once. Nothing else is counted.</param>
/// <param name="Transmissions">Separate transmissions; a packet repeated by three routers makes three.</param>
/// <param name="Packets">Separate packets, however many routers repeated them.</param>
public sealed record Comparison(TimeSpan Together, int Transmissions, int Packets, IReadOnlyList<HeardBy> Radios);

/// <summary>Combines what several radios heard.</summary>
public static class Merge
{
    // The same transmission reaches all radios at once; this only allows for slow Bluetooth.
    private static readonly TimeSpan SameTime = TimeSpan.FromSeconds(30);

    /// <summary>Receptions grouped by transmission, in order of time.</summary>
    public static List<List<Reception>> Transmissions(IEnumerable<Reception> receptions)
    {
        var groups = new List<List<Reception>>();
        var latest = new Dictionary<Guid, List<Reception>>();
        foreach (var r in receptions.OrderBy(r => r.Time))
        {
            if (latest.TryGetValue(r.Packet.Transmission, out var group)
                && r.Time - group[0].Time <= SameTime && !group.Exists(o => o.Radio == r.Radio))
            {
                group.Add(r);
                continue;
            }
            groups.Add(latest[r.Packet.Transmission] = [r]);
        }
        return groups;
    }

    /// <summary>What the radios heard between them: each transmission once, by the radio that heard it best.</summary>
    public static Snapshot Combine(IReadOnlyList<Snapshot> radios)
    {
        if (radios.Count == 1) return radios[0];
        var receptions = radios.SelectMany(s => s.Receptions).ToList();
        // A radio without the channel's key still heard the message, so copies come from what was received.
        var copies = receptions.Where(r => r.Packet.IsGroupText).ToLookup(r => r.Packet.Content);
        var messages = radios.SelectMany(s => s.Messages)
            .GroupBy(m => m.Copies[0].Packet.Content)
            .Select(g => new ChannelMessage(g.First().Text, copies[g.Key].OrderBy(c => c.Time).ToList()))
            .OrderBy(m => m.Copies[0].Time).ToList();
        return new Snapshot(
            Transmissions(receptions).Select(g => g.MaxBy(r => r.Snr)!).ToList(),
            // One radio may know where a node is while another only has its name.
            radios.SelectMany(s => s.Nodes).GroupBy(n => n.PublicKey).Select(g => g.FirstOrDefault(n => n.Position is not null) ?? g.First()).ToList(),
            messages,
            copies.Count - messages.Count,
            Union(radios.SelectMany(s => s.Listening)),
            radios.SelectMany(s => s.Channels).Distinct().ToList())
        {
            Sent = radios.SelectMany(s => s.Sent).ToList(),
            Pings = radios.SelectMany(s => s.Pings).OrderBy(p => p.Time).ToList(),
        };
    }

    /// <summary>Compares radios over the part of a period when all of them were listening.</summary>
    public static Comparison Compare(IReadOnlyList<(string Name, Snapshot Data)> radios, DateTimeOffset from, DateTimeOffset to)
    {
        var together = radios.Select(r => (IReadOnlyList<Listening>)r.Data.Listening).Aggregate(Overlap)
            .Where(l => l.End > from && l.Start < to)
            .Select(l => new Listening(l.Start > from ? l.Start : from, l.End < to ? l.End : to)).ToList();
        var next = 0;
        bool Listened(DateTimeOffset t)
        {
            while (next < together.Count && together[next].End < t) next++;
            return next < together.Count && together[next].Start <= t;
        }

        var heard = Transmissions(radios.SelectMany(r => r.Data.Receptions.Where(x => x.Time >= from && x.Time < to)))
            .Where(g => Listened(g[0].Time)).ToList();
        var byAll = heard.Where(g => g.Count == radios.Count).ToList();

        return new Comparison(
            together.Aggregate(TimeSpan.Zero, (sum, l) => sum + (l.End - l.Start)),
            heard.Count,
            heard.Select(g => g[0].Packet.Content).Distinct().Count(),
            radios.Select(radio =>
            {
                var mine = heard.Where(g => g.Exists(r => r.Radio == radio.Name)).ToList();
                return new HeardBy(radio.Name, mine.Count,
                    mine.Select(g => g[0].Packet.Content).Distinct().Count(),
                    mine.Count(g => g.Count == 1),
                    byAll.Count == 0 ? null : MeshView.Median(byAll.Select(g => g.First(r => r.Radio == radio.Name).Snr)));
            }).ToList());
    }

    public static List<Listening> Union(IEnumerable<Listening> periods)
    {
        var result = new List<Listening>();
        foreach (var p in periods.OrderBy(p => p.Start))
        {
            if (result.Count > 0 && p.Start <= result[^1].End)
            {
                if (p.End > result[^1].End) result[^1] = result[^1] with { End = p.End };
            }
            else result.Add(p);
        }
        return result;
    }

    private static List<Listening> Overlap(IReadOnlyList<Listening> a, IReadOnlyList<Listening> b)
    {
        a = Union(a);
        b = Union(b);
        var result = new List<Listening>();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            var start = a[i].Start > b[j].Start ? a[i].Start : b[j].Start;
            var end = a[i].End < b[j].End ? a[i].End : b[j].End;
            if (end > start) result.Add(new Listening(start, end));
            if (a[i].End < b[j].End) i++; else j++;
        }
        return result;
    }
}
