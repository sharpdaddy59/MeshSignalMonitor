namespace MeshSignalMonitor.Web;

/// <summary>Works out the current picture once and shares it with every open page.</summary>
public sealed class Feed(Recorder recorder, RadioMonitor radio) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(3);
    private volatile MeshView _view = new(recorder.Snapshot(), DateTimeOffset.Now);

    public MeshView View => _view;
    public LinkStatus Link => radio.Status;
    public event Action? Updated;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var version = -1;
        LinkStatus? link = null;
        using var timer = new PeriodicTimer(Tick);
        while (await timer.WaitForNextTickAsync(stop))
        {
            // Refresh now and then even when nothing arrives, so "5 min ago" keeps moving.
            if (recorder.Version == version && radio.Status == link && DateTimeOffset.Now - _view.Now < TimeSpan.FromSeconds(15))
                continue;
            version = recorder.Version;
            link = radio.Status;
            _view = new MeshView(recorder.Snapshot(), DateTimeOffset.Now);
            Updated?.Invoke();
        }
    }
}

public sealed class RadioService(RadioMonitor radio) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stop) => Task.Run(() => radio.RunAsync(stop), CancellationToken.None);
}
