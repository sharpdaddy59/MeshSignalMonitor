using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MeshSignalMonitor;

/// <summary>A group channel and its 128-bit key. Keys are only ever held in memory.</summary>
public sealed record Channel(string Name, byte[] Key)
{
    public static readonly Channel Public = new("Public", Convert.FromBase64String("izOH6cXN6mrJ5e26oRXNcg=="));

    public byte Hash => SHA256.HashData(Key)[0];
}

public sealed record GroupText(string Channel, DateTimeOffset Sent, string Sender, string Text)
{
    private const int PayloadGroupText = 5;

    /// <summary>Payload layout: channel hash, 2-byte HMAC, AES-128-ECB blocks of timestamp, type, "sender: text".</summary>
    public static GroupText? TryDecrypt(Packet packet, IEnumerable<Channel> channels)
    {
        var payload = packet.Payload;
        if (packet.PayloadType != PayloadGroupText || payload.Length < 3 + 16 || (payload.Length - 3) % 16 != 0)
            return null;

        foreach (var channel in channels.Where(c => c.Hash == payload[0]))
        {
            var macKey = new byte[32];
            channel.Key.CopyTo(macKey, 0);
            if (!HMACSHA256.HashData(macKey, payload.AsSpan(3)).AsSpan(0, 2).SequenceEqual(payload.AsSpan(1, 2)))
                continue;

            using var aes = Aes.Create();
            aes.Key = channel.Key;
            var plain = aes.DecryptEcb(payload.AsSpan(3), PaddingMode.None);
            if (plain[4] >> 2 != 0) return null; // not plain text

            var body = plain.AsSpan(5);
            var end = body.IndexOf((byte)0);
            var text = Encoding.UTF8.GetString(end < 0 ? body : body[..end]);
            var split = text.IndexOf(": ", StringComparison.Ordinal);
            return new GroupText(channel.Name,
                DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToUInt32(plain)).ToLocalTime(),
                split < 0 ? "" : text[..split],
                split < 0 ? text : text[(split + 2)..]);
        }
        return null;
    }
}

/// <summary>Group messages heard, one entry per message however many repeated copies arrived.</summary>
public sealed class MessageLog
{
    public const string Header = "first_heard,channel,sender,text,sent_time,copies,best_snr_db,paths";

    private sealed record Copy(DateTimeOffset Time, double Snr, Packet Packet);

    private readonly Dictionary<string, List<Copy>> _messages = [];

    /// <summary>Returns true for the first copy of a message.</summary>
    public bool Add(DateTimeOffset time, double snr, Packet packet)
    {
        if (packet.PayloadType != 5) return false;
        var key = Convert.ToHexString(packet.Payload); // identical in every repeated copy
        var isNew = !_messages.TryGetValue(key, out var copies);
        if (isNew) _messages[key] = copies = [];
        copies!.Add(new Copy(time, snr, packet));
        return isNew;
    }

    /// <summary>Messages on channels we hold no key for are left out.</summary>
    public string ToCsv(IReadOnlyCollection<Channel> channels)
    {
        var inv = CultureInfo.InvariantCulture;
        var csv = new StringBuilder().AppendLine(Header);
        foreach (var copies in _messages.Values.OrderBy(c => c[0].Time))
        {
            if (GroupText.TryDecrypt(copies[0].Packet, channels) is not { } message) continue;
            var paths = string.Join(" | ", copies.Select(c => string.Create(inv, $"{Route(c.Packet)} (SNR {c.Snr:0.00})")));
            csv.AppendLine(string.Join(',',
                copies[0].Time.ToString("yyyy-MM-dd HH:mm:ss", inv),
                Summary.Field(message.Channel), Summary.Field(message.Sender), Summary.Field(message.Text),
                message.Sent.ToString("yyyy-MM-dd HH:mm:ss", inv),
                copies.Count.ToString(inv), copies.Max(c => c.Snr).ToString("0.00", inv), Summary.Field(paths)));
        }
        return csv.ToString();
    }

    private static string Route(Packet packet) => packet.Hops == 0
        ? "no hops"
        : string.Join('>', packet.Path.Chunk(packet.HashSize).Select(Convert.ToHexStringLower));
}
