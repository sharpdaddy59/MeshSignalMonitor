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
}
