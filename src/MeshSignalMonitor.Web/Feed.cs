namespace MeshSignalMonitor.Web;

public sealed record RadioPicture(string Name, LinkStatus Link, bool Wanted, MeshView View)
{
    /// <summary>Null unless it can send right now.</summary>
    public RadioLink? Sending { get; init; }
    public IReadOnlyList<string> Channels { get; init; } = [];
}

/// <param name="All">What the radios heard between them.</param>
/// <param name="Comparison">Null unless at least two radios listened at the same time in the last day.</param>
public sealed record Picture(MeshView All, IReadOnlyList<RadioPicture> Radios, Comparison? Comparison);

/// <summary>Works out the current picture once and shares it with every open page.</summary>
public sealed class Feed(RadioHub hub, TestRunner tests) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(3);
    private volatile Picture _picture = Draw(hub.Radios);

    public Picture Picture => _picture;
    public event Action? Updated;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        List<object> last = [];
        using var timer = new PeriodicTimer(Tick);
        while (await timer.WaitForNextTickAsync(stop))
        {
            // Refresh now and then even when nothing arrives, so "5 min ago" keeps moving.
            var state = hub.Radios.SelectMany(r => new object[] { r.Recorder.Version, r.Monitor.Status, r.Wanted, r.Monitor.Link is not null }).Append(tests.Runs).ToList();
            if (state.SequenceEqual(last) && DateTimeOffset.Now - _picture.All.Now < TimeSpan.FromSeconds(15)) continue;
            last = state;
            Refresh();
        }
    }

    public void Refresh()
    {
        _picture = Draw(hub.Radios);
        Updated?.Invoke();
    }

    private static Picture Draw(IReadOnlyList<RadioHub.Radio> radios)
    {
        var now = DateTimeOffset.Now;
        var data = radios.Select(r => (r.Name, Data: r.Recorder.Snapshot())).ToList();
        var combined = data.Count == 0 ? new Snapshot([], [], [], 0, [], []) : Merge.Combine(data.Select(d => d.Data).ToList());
        var names = new RouterNames(combined);
        var day = now.AddDays(-1);
        var recent = data.Where(d => d.Data.Listening.Any(l => l.End > day)).ToList();
        var comparison = recent.Count < 2 ? null : Merge.Compare(recent, day);
        return new Picture(
            new MeshView(combined, now, names),
            radios.Zip(data, (r, d) => new RadioPicture(r.Name, r.Monitor.Status, r.Wanted, new MeshView(d.Data, now, names))
            {
                Sending = r.Monitor.Link, Channels = r.Recorder.Sendable(),
            }).ToList(),
            comparison is { Together.TotalMinutes: >= 1 } ? comparison : null);
    }
}

/// <summary>Which radio this browser tab is looking at, or null for all.</summary>
public sealed class Selection
{
    public string? Radio { get; set; }

    /// <summary>Whether the radio comparison shows its table.</summary>
    public bool CompareOpen { get; set; }
}
