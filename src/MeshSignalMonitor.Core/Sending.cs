using System.Text;

namespace MeshSignalMonitor;

/// <summary>A channel message this app asked a radio to send.</summary>
/// <param name="IdBytes">Bytes per router ID the radio asked for, if it told. Old repeaters drop packets with more than 1.</param>
public sealed record SentMessage(DateTimeOffset Time, string Radio, GroupText Text, int? IdBytes);

/// <summary>A connected radio that is ready to send.</summary>
/// <param name="Sender">The name others see.</param>
/// <param name="Transmit">One call at a time. Sends text to a channel slot with the given timestamp; throws unless the radio accepted it.</param>
public sealed record RadioLink(string Sender, int? IdBytes, Func<byte, DateTimeOffset, string, Task> Transmit)
{
    /// <summary>Where the radio says it is, if it has been told.</summary>
    public Position? Position { get; init; }

    /// <summary>One call at a time, and not while <see cref="Transmit"/> runs. Pings, then listens for answers that long.</summary>
    public Func<TimeSpan, Task<IReadOnlyList<PingReply>>>? SendPing { get; init; }

    private const int MaxText = 160; // the firmware cuts off "sender: text" beyond this many bytes

    public int MaxBytes => MaxText - Encoding.UTF8.GetByteCount(Sender) - 2;

    /// <summary>What will be sent: one line, without control characters.</summary>
    public static string Tidy(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();

    public int BytesLeft(string text) => MaxBytes - Encoding.UTF8.GetByteCount(Tidy(text));
}

/// <summary>A message as shown in the conversation: heard, sent from here, or both.</summary>
public sealed record Exchange(GroupText Text, DateTimeOffset Time, IReadOnlyList<Reception> Copies, SentMessage? Sent)
{
    /// <summary>IDs of the routers that took the message straight from its sender, first heard first.</summary>
    public IReadOnlyList<string> FirstRouters { get; } =
        Copies.Where(c => c.Packet is { IsFlood: true, Hops: > 0 }).Select(c => c.Packet.PathIds()[0]).Distinct().ToList();

    /// <summary>Heard and sent messages together, oldest first.</summary>
    public static IReadOnlyList<Exchange> All(Snapshot data)
    {
        // Channel, time, sender and text together identify a message, also after a restart.
        var sent = data.Sent.DistinctBy(s => s.Text).ToDictionary(s => s.Text);
        var heard = data.Messages.Select(m => sent.Remove(m.Text, out var mine)
            ? new Exchange(m.Text, mine.Time, m.Copies, mine)
            : new Exchange(m.Text, m.Copies[0].Time, m.Copies, null)).ToList();
        return heard.Concat(sent.Values.Select(s => new Exchange(s.Text, s.Time, [], s))).OrderBy(e => e.Time).ToList();
    }
}
