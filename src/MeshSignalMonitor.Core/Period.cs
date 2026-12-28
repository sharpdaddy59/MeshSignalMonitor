using System.Globalization;

namespace MeshSignalMonitor;

/// <summary>A note on something that changed, such as a radio being moved. For one radio, or for all when it names none.</summary>
public sealed record Marker(DateTimeOffset Time, string Note, string? Radio = null);

/// <summary>Keeps the markers, oldest first. They live in a file of their own, so the packet log stays a plain log.</summary>
public sealed class MarkerLog
{
    public const int MaxNote = 60;

    private readonly Lock _gate = new();
    private readonly string _path;
    private volatile IReadOnlyList<Marker> _all;

    public IReadOnlyList<Marker> All => _all;

    /// <summary>When things last changed for a radio, or for all of them when none is named. The earliest possible time if never.</summary>
    public DateTimeOffset LastChange(string? radio) =>
        _all.Where(m => m.Radio is null || m.Radio == radio).Select(m => m.Time).DefaultIfEmpty().Max();

    public MarkerLog(string dataFolder)
    {
        _path = Path.Combine(dataFolder, "markers.tsv");
        var all = new List<Marker>();
        if (File.Exists(_path))
            foreach (var parts in File.ReadLines(_path).Select(l => l.Split('\t', 3)))
                if (parts.Length == 3 && parts[2].Length > 0
                    && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, out var time))
                    all.Add(new Marker(time, parts[2], parts[1].Length == 0 ? null : parts[1]));
        _all = all.OrderBy(m => m.Time).ToList();
    }

    /// <summary>Keeps a marker. Returns the reason if that isn't possible.</summary>
    public string? Add(DateTimeOffset time, string note, string? radio, DateTimeOffset now)
    {
        note = string.Concat(note.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (note.Length == 0) return "Say in a few words what changed.";
        if (note.Length > MaxNote) return $"Keep the note to {MaxNote} characters.";
        if (time > now) return "A marker can't be in the future.";
        lock (_gate)
        {
            if (_all.Any(m => m.Time == time)) return "There is already a marker at that time.";
            return Save([.. _all.Append(new Marker(time, note, radio)).OrderBy(m => m.Time)]);
        }
    }

    public string? Remove(Marker marker)
    {
        lock (_gate) return Save(_all.Where(m => m != marker).ToList());
    }

    private string? Save(List<Marker> all)
    {
        try
        {
            File.WriteAllText(_path + ".tmp", string.Concat(all.Select(m => $"{m.Time:O}\t{m.Radio}\t{m.Note}\n")));
            File.Move(_path + ".tmp", _path, overwrite: true);
            _all = all;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not save the markers: {e.Message}";
        }
    }
}

/// <summary>A stretch of time to look at, so that what was recorded before and after a change isn't mixed together.</summary>
/// <param name="Key">Names the choice, also while its times move along with the clock.</param>
/// <param name="From">The earliest possible time when there is no start.</param>
/// <param name="Live">Whether it runs up to now.</param>
public sealed record Period(string Key, string Label, DateTimeOffset From, DateTimeOffset To, bool Live)
{
    public const string Default = "last:24";

    private static readonly (int Hours, string Name)[] Lengths = [(4, "4 hours"), (24, "24 hours"), (168, "7 days"), (720, "30 days")];

    /// <summary>A fixed length of time up to now.</summary>
    public bool Rolling => Key.StartsWith("last:", StringComparison.Ordinal);

    /// <summary>One of the choices that are always there, as opposed to a marker's or a test's.</summary>
    public bool Preset => Rolling || Key == "all";

    public static IReadOnlyList<Period> Presets(DateTimeOffset now) =>
    [
        .. Lengths.Select(l => new Period($"last:{l.Hours}", $"Last {l.Name}", now.AddHours(-l.Hours), now, true)),
        new Period("all", "Everything", DateTimeOffset.MinValue, now, true),
    ];

    /// <summary>
    /// Markers cut time into periods: each runs from its marker to the next one, the last one up to now.
    /// Newest first, and then what came before them all.
    /// </summary>
    /// <param name="radio">Leaves out markers for other radios. Null to use every marker.</param>
    public static IReadOnlyList<Period> Between(IReadOnlyList<Marker> markers, string? radio, DateTimeOffset now)
    {
        var mine = markers.Where(m => m.Time <= now && (radio is null || m.Radio is null || m.Radio == radio)).OrderBy(m => m.Time).ToList();
        var periods = new List<Period>();
        for (var i = mine.Count - 1; i >= 0; i--)
        {
            var key = $"marker:{mine[i].Time.UtcTicks}";
            periods.Add(i == mine.Count - 1
                ? new Period(key, $"Since {mine[i].Note}", mine[i].Time, now, true)
                : new Period(key, $"From {mine[i].Note} to {mine[i + 1].Note}", mine[i].Time, mine[i + 1].Time, false));
        }
        if (mine.Count > 0) periods.Add(new Period("before", $"Before {mine[0].Note}", DateTimeOffset.MinValue, mine[0].Time, false));
        return periods;
    }

    /// <summary>The time a test took: from its start until one more interval after its last message.</summary>
    public static Period Of(TestRun run, DateTimeOffset now)
    {
        var running = run.State == TestState.Running;
        var end = (run.Shots.Count > 0 ? run.Shots[^1].Time : run.Started).AddMinutes(run.Plan.Minutes);
        if (running || end > now) end = now;
        return new Period($"test:{run.Number}", $"During test {run.Number}", run.Started, end, running);
    }

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<Period> During(IReadOnlyList<TestRun> runs, DateTimeOffset now) =>
        runs.Reverse().Select(r => Of(r, now)).ToList();
}
