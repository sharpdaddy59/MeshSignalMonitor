namespace MeshSignalMonitor;

/// <summary>One packet as heard by one radio. The radio is recorded so that several can be compared later.</summary>
public sealed record Reception(DateTimeOffset Time, string Radio, double Snr, int Rssi, Packet Packet)
{
    /// <summary>ID of the router that was actually heard, if the packet tells.</summary>
    public string? RouterId { get; } = Packet.Transmitter();
}

/// <summary>A period during which the radio was connected and listening.</summary>
public readonly record struct Listening(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Overlap(DateTimeOffset from, DateTimeOffset to)
    {
        var start = Start > from ? Start : from;
        var end = End < to ? End : to;
        return end > start ? end - start : TimeSpan.Zero;
    }
}

public sealed record ChannelMessage(GroupText Text, IReadOnlyList<Reception> Copies);

/// <summary>A consistent copy of everything recorded so far.</summary>
public sealed record Snapshot(
    IReadOnlyList<Reception> Receptions,
    IReadOnlyCollection<Node> Nodes,
    IReadOnlyList<ChannelMessage> Messages,
    int UnreadableMessages,
    IReadOnlyList<Listening> Listening,
    IReadOnlyList<string> Channels)
{
    /// <summary>Messages sent from here, whether or not a copy of them was ever heard.</summary>
    public IReadOnlyList<SentMessage> Sent { get; init; } = [];

    /// <summary>Pings sent from here, oldest first.</summary>
    public IReadOnlyList<Ping> Pings { get; init; } = [];

    /// <summary>Only what was recorded from one time up to another. A message belongs where its first copy was heard.</summary>
    public Snapshot Within(DateTimeOffset from, DateTimeOffset to) => this with
    {
        Receptions = Receptions.Where(r => r.Time >= from && r.Time < to).ToList(),
        Messages = Messages.Where(m => m.Copies[0].Time >= from && m.Copies[0].Time < to).ToList(),
        Listening = Listening.Where(l => l.End > from && l.Start < to)
            .Select(l => new Listening(l.Start > from ? l.Start : from, l.End < to ? l.End : to)).ToList(),
        Sent = Sent.Where(s => s.Time >= from && s.Time < to).ToList(),
        Pings = Pings.Where(p => p.Time >= from && p.Time < to).ToList(),
    };
}
