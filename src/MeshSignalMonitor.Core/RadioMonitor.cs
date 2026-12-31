using System.Runtime.InteropServices;

namespace MeshSignalMonitor;

public enum LinkState { Off, Connecting, Connected, Retrying }

public sealed record LinkStatus(LinkState State, string Detail, DateTimeOffset Since);

/// <summary>Keeps one radio connected, recording and regularly saved until cancelled.</summary>
public sealed class RadioMonitor(string device, Recorder recorder, TimeSpan saveInterval)
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);
    private volatile LinkStatus _status = new(LinkState.Off, "Not started", DateTimeOffset.Now);

    private volatile RadioLink? _link;
    private readonly SemaphoreSlim _sending = new(1);
    private DateTimeOffset _lastStamp;

    public LinkStatus Status => _status;

    /// <summary>Null unless the radio is connected and ready to send.</summary>
    public RadioLink? Link => _link;

    /// <summary>Called each time the radio has connected and told about itself.</summary>
    public Action<RadioLink>? Ready { get; set; }

    /// <summary>Transmits a message on the mesh. Throws an IOException with the reason if that failed.</summary>
    public async Task<SentMessage> SendAsync(string channel, string text)
    {
        await _sending.WaitAsync();
        try
        {
            var link = _link ?? throw new IOException($"{device} isn't ready to send.");
            var slot = recorder.SlotOf(channel) ?? throw new IOException($"{device} doesn't have the channel {channel}.");
            text = RadioLink.Tidy(text);
            if (text.Length == 0) throw new IOException("There is nothing to send.");
            if (link.BytesLeft(text) < 0) throw new IOException("The message is too long.");

            // Whole seconds are all that is sent, and the same text in the same second would be taken for a repeat.
            var now = DateTimeOffset.Now;
            var stamp = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()).ToLocalTime();
            if (stamp <= _lastStamp) stamp = _lastStamp.AddSeconds(1);
            _lastStamp = stamp;
            try { await link.Transmit(slot, stamp, text); }
            catch (Exception e) when (e is not IOException)
            {
                throw new IOException("The connection was lost while sending. The message may or may not have been sent.", e);
            }
            var sent = new SentMessage(now, device, new GroupText(channel, stamp, link.Sender, text), link.IdBytes);
            recorder.RecordSent(sent);
            return sent;
        }
        finally { _sending.Release(); }
    }

    /// <summary>Asks the repeaters within direct reach how well they hear this radio. Throws an IOException with the reason if that failed.</summary>
    public async Task<Ping> PingAsync()
    {
        await _sending.WaitAsync();
        try
        {
            var send = _link?.SendPing ?? throw new IOException($"{device} isn't ready to ping.");
            var time = DateTimeOffset.Now;
            IReadOnlyList<PingReply> replies;
            try { replies = await send(Ping.Listen); }
            catch (Exception e) when (e is not IOException)
            {
                throw new IOException("The connection was lost during the ping.", e);
            }
            var ping = new Ping(time, device, replies);
            recorder.RecordPing(ping);
            return ping;
        }
        finally { _sending.Release(); }
    }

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
                try
                {
                    await BleRadio.RunAsync(device, recorder, name =>
                    {
                        recorder.MarkListening(DateTimeOffset.Now);
                        if (_status.State != LinkState.Connected) Set(LinkState.Connected, name);
                    }, link =>
                    {
                        _link = link;
                        Ready?.Invoke(link);
                    }, stop);
                }
                finally { _link = null; }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                recorder.Say($"[{DateTime.Now:HH:mm:ss}] {e.Message} Retrying in {RetryDelay.TotalSeconds:0} s.");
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
