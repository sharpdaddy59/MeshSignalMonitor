namespace MeshSignalMonitor.Web;

public sealed record RadioPicture(string Name, LinkStatus Link, bool Wanted, MeshView View)
{
    /// <summary>Null unless it can send right now.</summary>
    public RadioLink? Sending { get; init; }
    public IReadOnlyList<string> Channels { get; init; } = [];

    /// <summary>Where the radio is, if known.</summary>
    public Position? Place { get; init; }
}

/// <param name="All">What the radios heard between them.</param>
public sealed record Picture(MeshView All, IReadOnlyList<RadioPicture> Radios);

/// <summary>Works out the current picture once and shares it with every open page.</summary>
public sealed class Feed(RadioHub hub, TestRunner tests, MarkerLog markers) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(3);
    private volatile Picture _picture = Draw(hub, markers);

    public Picture Picture => _picture;
    public event Action? Updated;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        List<object> last = [];
        using var timer = new PeriodicTimer(Tick);
        while (await timer.WaitForNextTickAsync(stop))
        {
            // Refresh now and then even when nothing arrives, so "5 min ago" keeps moving.
            var state = hub.Radios.SelectMany(r => new object[] { r.Recorder.Version, r.Monitor.Status, r.Wanted, r.Monitor.Link is not null, hub.PositionOf(r.Name)?.ToString() ?? "" }).Append(tests.Runs).Append(markers.All).ToList();
            if (state.SequenceEqual(last) && DateTimeOffset.Now - _picture.All.Now < TimeSpan.FromSeconds(15)) continue;
            last = state;
            Refresh();
        }
    }

    public void Refresh()
    {
        _picture = Draw(hub, markers);
        Updated?.Invoke();
    }

    private static Picture Draw(RadioHub hub, MarkerLog markers)
    {
        var radios = hub.Radios;
        var now = DateTimeOffset.Now;
        var data = radios.Select(r => (r.Name, Data: r.Recorder.Snapshot())).ToList();
        var combined = data.Count == 0 ? new Snapshot([], [], [], 0, [], []) : Merge.Combine(data.Select(d => d.Data).ToList());
        var names = new RouterNames(combined);
        return new Picture(
            new MeshView(combined, now, names, markers.LastChange(null)),
            radios.Zip(data, (r, d) => new RadioPicture(r.Name, r.Monitor.Status, r.Wanted, new MeshView(d.Data, now, names, markers.LastChange(r.Name)))
            {
                Sending = r.Monitor.Link, Channels = r.Recorder.Sendable(), Place = hub.PositionOf(r.Name),
            }).ToList());
    }
}

/// <summary>What this browser tab is looking at.</summary>
public sealed class Selection
{
    /// <summary>Null for all radios.</summary>
    public string? Radio { get; set; }

    /// <summary>The key of the chosen <see cref="MeshSignalMonitor.Period"/>.</summary>
    public string Period { get; set; } = MeshSignalMonitor.Period.Default;

    /// <summary>The channel whose messages show. Null for all of them.</summary>
    public string? Channel { get; set; }

    /// <summary>Whether the radio comparison shows its table.</summary>
    public bool CompareOpen { get; set; }

    /// <summary>Whether distances show in miles. Starts as is usual where the PC is set to be.</summary>
    public bool Miles { get; set; } = !System.Globalization.RegionInfo.CurrentRegion.IsMetric;
}
