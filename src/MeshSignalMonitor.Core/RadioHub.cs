namespace MeshSignalMonitor;

/// <summary>All radios in use, each recording on its own.</summary>
public sealed class RadioHub(RadioStore store) : IAsyncDisposable
{
    public sealed class Radio(string name, Recorder recorder)
    {
        internal CancellationTokenSource? Stop;
        internal Task Running = Task.CompletedTask;

        public string Name => name;
        public Recorder Recorder => recorder;
        public RadioMonitor Monitor { get; } = new(name, recorder, TimeSpan.FromMinutes(5));

        /// <summary>Whether the user wants it connected, even if it is out of reach just now.</summary>
        public bool Wanted => Stop is { IsCancellationRequested: false };
    }

    private readonly SemaphoreSlim _gate = new(1);
    private volatile IReadOnlyList<Radio> _radios = [];

    public IReadOnlyList<Radio> Radios => _radios;

    public Position? PositionOf(string name) => store.Radios.FirstOrDefault(r => r.Name == name)?.Position;

    public void SetPosition(string name, Position? position) => store.SetPosition(name, position);

    /// <summary>Opens the records of every known radio, and connects those that were in use last time.</summary>
    public async Task StartAsync(bool connect)
    {
        foreach (var known in store.Radios)
        {
            Open(known);
            if (connect && known.Connect) await ConnectAsync(known.Name);
        }
    }

    public async Task ConnectAsync(string name)
    {
        await _gate.WaitAsync();
        try
        {
            var known = store.GetOrAdd(name);
            var radio = _radios.FirstOrDefault(r => r.Name == known.Name) ?? Open(known);
            if (radio.Wanted) return;
            await radio.Running;
            radio.Stop = new CancellationTokenSource();
            var token = radio.Stop.Token;
            radio.Running = Task.Run(() => radio.Monitor.RunAsync(token), CancellationToken.None);
            store.SetConnect(known.Name, true);
        }
        finally { _gate.Release(); }
    }

    public async Task DisconnectAsync(string name)
    {
        await _gate.WaitAsync();
        try
        {
            if (_radios.FirstOrDefault(r => r.Name == name) is not { Wanted: true } radio) return;
            store.SetConnect(name, false);
            radio.Stop!.Cancel();
            await radio.Running;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Sends a channel message. Throws an IOException with the reason if that failed.</summary>
    public Task<SentMessage> SendAsync(string name, string channel, string text) =>
        _radios.FirstOrDefault(r => r.Name == name)?.Monitor.SendAsync(channel, text) ?? throw new IOException($"There is no radio {name}.");

    /// <summary>Whether the radio is connected and has the channel.</summary>
    public bool CanSend(string name, string channel) =>
        _radios.FirstOrDefault(r => r.Name == name) is { Monitor.Link: not null } radio && radio.Recorder.SlotOf(channel) is not null;

    /// <summary>Pings from a radio. Throws an IOException with the reason if that failed.</summary>
    public Task<Ping> PingAsync(string name) =>
        _radios.FirstOrDefault(r => r.Name == name)?.Monitor.PingAsync() ?? throw new IOException($"There is no radio {name}.");

    public bool CanPing(string name) => _radios.FirstOrDefault(r => r.Name == name) is { Monitor.Link.SendPing: not null };

    private Radio Open(KnownRadio known)
    {
        var radio = new Radio(known.Name, new Recorder(store.FolderOf(known), known.Name) { ConsolePrefix = known.Name + "  " });
        // Where the radio says it is will do until the user says otherwise.
        radio.Monitor.Ready = link => store.SetPosition(known.Name, link.Position, onlyIfUnknown: true);
        _radios = [.. _radios, radio];
        return radio;
    }

    /// <summary>Stops everything without forgetting which radios were in use.</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        foreach (var radio in _radios) radio.Stop?.Cancel();
        await Task.WhenAll(_radios.Select(r => r.Running));
        foreach (var radio in _radios) radio.Recorder.Dispose();
        _radios = [];
        _gate.Release();
    }
}
