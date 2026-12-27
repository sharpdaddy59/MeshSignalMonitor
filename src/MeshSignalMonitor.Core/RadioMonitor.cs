using System.Runtime.InteropServices;

namespace MeshSignalMonitor;

public enum LinkState { Off, Connecting, Connected, Retrying }

public sealed record LinkStatus(LinkState State, string Detail, DateTimeOffset Since);

/// <summary>Keeps one radio connected, recording and regularly saved until cancelled.</summary>
public sealed class RadioMonitor(string device, Recorder recorder, TimeSpan saveInterval)
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);
    private volatile LinkStatus _status = new(LinkState.Off, "Not started", DateTimeOffset.Now);

    public LinkStatus Status => _status;

    public async Task RunAsync(CancellationToken stop)
    {
        using var awake = new KeepAwake();
        recorder.Save();
        var saving = SaveRegularlyAsync(stop);

        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (_status.State != LinkState.Retrying) Set(LinkState.Connecting, $"Looking for {device}");
                await BleRadio.RunAsync(device, recorder, name =>
                {
                    recorder.MarkListening(DateTimeOffset.Now);
                    if (_status.State != LinkState.Connected) Set(LinkState.Connected, name);
                }, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {e.Message} Retrying in {RetryDelay.TotalSeconds:0} s.");
                Set(LinkState.Retrying, e.Message);
                try { await Task.Delay(RetryDelay, stop); }
                catch (OperationCanceledException) { break; }
            }
        }

        await saving;
        recorder.Save();
        Set(LinkState.Off, "Stopped");
    }

    private void Set(LinkState state, string detail) =>
        _status = new LinkStatus(state, detail, _status.State == state ? _status.Since : DateTimeOffset.Now);

    private async Task SaveRegularlyAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(saveInterval);
        try { while (await timer.WaitForNextTickAsync(stop)) recorder.Save(); }
        catch (OperationCanceledException) { }
    }
}

/// <summary>Stops Windows idle-sleeping. The request belongs to a thread, so it gets one of its own.</summary>
public sealed partial class KeepAwake : IDisposable
{
    private readonly ManualResetEventSlim _done = new();

    public KeepAwake() => new Thread(() =>
    {
        SetThreadExecutionState(0x80000000 | 0x00000001);
        _done.Wait();
    }) { IsBackground = true, Name = "KeepAwake" }.Start();

    public void Dispose() => _done.Set();

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
