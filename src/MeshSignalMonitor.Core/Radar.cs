namespace MeshSignalMonitor;

public static class Geo
{
    private const double EarthKm = 6371.0088;

    private static double Rad(double degrees) => degrees * Math.PI / 180;

    /// <summary>The distance over the ground, in km.</summary>
    public static double Km(Position a, Position b)
    {
        var (lat1, lat2) = (Rad(a.Latitude), Rad(b.Latitude));
        var h = Math.Pow(Math.Sin((lat2 - lat1) / 2), 2)
            + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(Rad(b.Longitude - a.Longitude) / 2), 2);
        return 2 * EarthKm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>The compass direction to set out in, in degrees clockwise from north, from 0 up to 360.</summary>
    public static double Bearing(Position from, Position to)
    {
        var (lat1, lat2, lon) = (Rad(from.Latitude), Rad(to.Latitude), Rad(to.Longitude - from.Longitude));
        var degrees = Math.Atan2(Math.Sin(lon) * Math.Cos(lat2),
            Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(lon)) * 180 / Math.PI;
        return (degrees + 360) % 360;
    }

    private static readonly string[] Points = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    public static string Compass(double bearing) => Points[(int)Math.Round(bearing / 45) % 8];
}

/// <summary>A router with a known position, seen from where the radio is.</summary>
/// <param name="Fits">How many routers the ID fits. With more than one, this is the nearest of them: a guess.</param>
public sealed record Placed(Node Node, double Km, double Bearing, int Fits)
{
    public bool Guess => Fits > 1;
}

/// <summary>Finds where the router behind an ID is.</summary>
public sealed class Places(IEnumerable<Node> nodes, Position centre)
{
    private readonly List<Node> _routers = nodes.Where(n => n.Type is NodeType.Repeater or NodeType.Room).ToList();

    /// <summary>
    /// Null when no router that fits the ID tells its position. A short ID can fit several routers:
    /// then the nearest is taken, as only a router within radio range can have been heard or have heard us.
    /// </summary>
    private readonly Dictionary<string, int> _fits = [];

    /// <summary>How many known routers an ID fits. More than one means it doesn't say for sure who it was.</summary>
    public int Fits(string id)
    {
        if (!_fits.TryGetValue(id, out var count))
            _fits[id] = count = _routers.Count(n => n.PublicKey.StartsWith(id, StringComparison.Ordinal));
        return count;
    }

    public Placed? Find(string id)
    {
        var fits = _routers.Where(n => n.PublicKey.StartsWith(id, StringComparison.Ordinal)).ToList();
        return fits.Where(n => n.Position is not null)
            .Select(n => new Placed(n, Geo.Km(centre, n.Position!.Value), Geo.Bearing(centre, n.Position!.Value), fits.Count))
            .MinBy(p => p.Km);
    }
}

/// <summary>One router on the radar.</summary>
/// <param name="Id">The ID it goes by on the other pages, or null if it was never heard itself.</param>
/// <param name="Heard">Its packets as received here. Empty if it only shows because it picked up a message.</param>
/// <param name="PickedUp">How many messages sent from here it took straight from the radio.</param>
/// <param name="UnsureHeard">
/// How many of its packets carried only a short ID that fits several routers. They are counted as its own
/// because it is the only one of those heard here, or the nearest, which is likely but not certain.
/// </param>
/// <param name="UnsurePickedUp">The same for the messages it picked up.</param>
public sealed record RadarPoint(Placed Place, string? Id, IReadOnlyList<Reception> Heard, int PickedUp, int UnsureHeard = 0, int UnsurePickedUp = 0)
{
    public string Name => Place.Node.Name;

    /// <summary>Whether nothing says for sure that this is the router.</summary>
    public bool Guess => UnsureHeard == Heard.Count && UnsurePickedUp == PickedUp;

    /// <summary>Whether it may be another router that picked up all of these messages.</summary>
    public bool PickedUpIsGuess => PickedUp > 0 && UnsurePickedUp == PickedUp;
    public double? Snr { get; } = Heard.Count == 0 ? null : MeshView.Median(Heard.Select(r => r.Snr));
}

/// <summary>A router that can't be drawn, because nothing that fits its ID tells where it is.</summary>
public sealed record Unplaced(string Id, string Name, int Packets, int PickedUp);

/// <summary>The routers a radio hears, and those that pick up its messages, by distance and direction.</summary>
/// <param name="Sent">Messages sent from here in the period, picked up or not.</param>
public sealed record Radar(IReadOnlyList<RadarPoint> Points, IReadOnlyList<Unplaced> Unplaced, int Sent)
{
    /// <param name="nodes">
    /// Every node known, also to other radios. With only its own, a radio would place a short ID
    /// at some far router for want of knowing the near one that fits as well.
    /// </param>
    public static Radar Of(MeshView seen, Position centre, IEnumerable<Node>? nodes = null)
    {
        var places = new Places(nodes ?? seen.Data.Nodes, centre);
        var sent = Exchange.All(seen.Data).Where(m => m.Sent is not null).ToList();
        // A message counts as surely picked up by a router if any copy of it names that router in full.
        var picked = sent
            .SelectMany(m => m.FirstRouters.GroupBy(seen.Resolve).Select(g => (Id: g.Key, Unsure: g.All(raw => places.Fits(raw) > 1))))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => (Count: g.Count(), Unsure: g.Count(x => x.Unsure)));
        var heard = seen.Routers.ToDictionary(r => r.Id);

        var all = heard.Keys.Concat(picked.Keys).Distinct()
            .Select(id => (Id: id, View: heard.GetValueOrDefault(id), Picked: picked.GetValueOrDefault(id), Place: places.Find(id)))
            .ToList();

        // One router can go by IDs of different lengths. It is drawn once, as its surest self.
        var points = all.Where(x => x.Place is not null)
            .GroupBy(x => x.Place!.Node.PublicKey)
            .Select(g => new RadarPoint(
                g.MinBy(x => x.Place!.Fits).Place!,
                g.Where(x => x.View is not null).OrderByDescending(x => x.Id.Length).Select(x => x.Id).FirstOrDefault(),
                g.SelectMany(x => x.View?.Receptions ?? []).OrderBy(r => r.Time).ToList(),
                g.Sum(x => x.Picked.Count),
                g.Sum(x => x.View?.Receptions.Count(r => places.Fits(r.RouterId!) > 1) ?? 0),
                g.Sum(x => x.Picked.Unsure)))
            .OrderBy(p => p.Place.Km)
            .ToList();
        var unplaced = all.Where(x => x.Place is null)
            .Select(x => new Unplaced(x.Id, seen.Describe(x.Id), x.View?.Receptions.Count ?? 0, x.Picked.Count))
            .OrderByDescending(u => u.PickedUp).ThenByDescending(u => u.Packets)
            .ToList();
        return new Radar(points, unplaced, sent.Count);
    }

    /// <summary>
    /// A round distance for the outer ring that takes in nearly all points. One router with a wrong
    /// position would otherwise squeeze all the others into the middle.
    /// </summary>
    public static double Range(IEnumerable<double> distances)
    {
        var sorted = distances.Order().ToList();
        if (sorted.Count == 0) return Steps[4];
        var reach = sorted[(int)Math.Ceiling(sorted.Count * 0.9) - 1];
        return Steps.FirstOrDefault(s => s >= reach, Steps[^1]);
    }

    public static readonly IReadOnlyList<double> Steps = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000];
}
