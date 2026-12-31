using System.Globalization;

namespace MeshSignalMonitor;

/// <summary>One repeater's answer to a ping.</summary>
/// <param name="Id">The start of its public key, in hex.</param>
/// <param name="HeardUs">How well it received the ping, as SNR in dB.</param>
/// <param name="Snr">How well its answer was received here, in dB.</param>
public sealed record PingReply(string Id, double HeardUs, double Snr, int Rssi);

/// <summary>
/// A request to every repeater within direct reach to say how well it heard the request.
/// Neither the request nor the answers are passed on by anyone.
/// </summary>
/// <param name="Replies">Best heard first. Empty if nobody answered.</param>
public sealed record Ping(DateTimeOffset Time, string Radio, IReadOnlyList<PingReply> Replies)
{
    /// <summary>How long answers are waited for. Repeaters answer after a random delay of a few seconds at most.</summary>
    public static readonly TimeSpan Listen = TimeSpan.FromSeconds(10);

    public const string CsvHeader = "time,repeater,heard_you_snr_db,snr_db,rssi_dbm";

    private const byte CmdSendControlData = 55, PushControlData = 0x8E;
    private const byte DiscoverRequest = 0x80, DiscoverReply = 0x90, PrefixOnly = 1, Repeaters = 1 << 2;
    private const int PrefixBytes = 8;

    /// <summary>code, request type with flags, node types wanted, tag[4]. The tag comes back in every answer.</summary>
    public static byte[] Request(uint tag) => [CmdSendControlData, DiscoverRequest | PrefixOnly, Repeaters, .. BitConverter.GetBytes(tag)];

    /// <summary>
    /// Reads an answer to the request with this tag: code, SNR x 4, RSSI, path length, then the packet's own
    /// reply type with node type, SNR x 4 of the request as the repeater received it, tag[4], public key.
    /// </summary>
    public static PingReply? TryReadReply(ReadOnlySpan<byte> frame, uint tag) =>
        frame.Length >= 10 + PrefixBytes && frame[0] == PushControlData && (frame[4] & 0xF0) == DiscoverReply
        && BitConverter.ToUInt32(frame[6..10]) == tag
            ? new PingReply(Convert.ToHexStringLower(frame[10..]), (sbyte)frame[5] / 4.0, (sbyte)frame[1] / 4.0, (sbyte)frame[2])
            : null;

    /// <summary>One line for each answer, or a line with only the time if there were none.</summary>
    public string ToCsv() => Replies.Count == 0
        ? $"{Time:O},,,,\n"
        : string.Concat(Replies.Select(r => string.Create(CultureInfo.InvariantCulture, $"{Time:O},{r.Id},{r.HeardUs},{r.Snr},{r.Rssi}\n")));

    public static List<Ping> FromCsv(IEnumerable<string> lines, string radio)
    {
        var pings = new List<(DateTimeOffset Time, List<PingReply> Replies)>();
        foreach (var parts in lines.Select(l => l.Split(',')))
        {
            if (parts.Length != 5 || !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, out var time)) continue;
            if (pings.Count == 0 || pings[^1].Time != time) pings.Add((time, []));
            if (parts[1].Length > 0 && parts[1].All(char.IsAsciiHexDigit)
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var heardUs)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var snr)
                && int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rssi))
                pings[^1].Replies.Add(new PingReply(parts[1], heardUs, snr, rssi));
        }
        return pings.Select(p => new Ping(p.Time, radio, p.Replies)).ToList();
    }
}

/// <param name="Answered">How many of the pings it answered.</param>
/// <param name="HeardUs">Typical SNR at which it received the pings, in dB.</param>
/// <param name="Snr">Typical SNR at which its answers were received, in dB.</param>
public sealed record PingRouter(string Id, int Answered, double HeardUs, double Snr);

/// <param name="Counted">Pings certainly sent.</param>
/// <param name="Answered">Pings that at least one repeater answered.</param>
/// <param name="Routers">Most answers first.</param>
public sealed record PingSummary(string Radio, int Counted, int NotCounted, int Answered, IReadOnlyList<PingRouter> Routers)
{
    /// <summary>What a ping test found for each of its radios.</summary>
    public static IReadOnlyList<PingSummary> Of(TestRun run) => run.Plan.Radios.Select(radio =>
    {
        var shots = run.Shots.Where(s => s.Radio == radio).ToList();
        var pings = shots.Select(s => s.Ping).OfType<Ping>().ToList();
        return new PingSummary(radio, pings.Count, shots.Count - pings.Count, pings.Count(p => p.Replies.Count > 0),
            pings.SelectMany(p => p.Replies).GroupBy(r => r.Id)
                .Select(g => new PingRouter(g.Key, g.Count(), MeshView.Median(g.Select(r => r.HeardUs)), MeshView.Median(g.Select(r => r.Snr))))
                .OrderByDescending(r => r.Answered).ThenByDescending(r => r.HeardUs).ThenBy(r => r.Id, StringComparer.Ordinal).ToList());
    }).ToList();
}
