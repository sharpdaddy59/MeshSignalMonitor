using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MeshSignalMonitor;

public enum NodeType { None = 0, Chat = 1, Repeater = 2, Room = 3, Sensor = 4 }

/// <summary>Where a node says it is, in degrees. Its owner sets this, so it can be rough or wrong.</summary>
public readonly record struct Position(double Latitude, double Longitude)
{
    /// <summary>From the two whole numbers the radios send (millionths of a degree). Null when unset or impossible.</summary>
    public static Position? From(int latitude, int longitude) =>
        (latitude, longitude) == (0, 0) || Math.Abs(latitude) > 90_000_000 || Math.Abs(longitude) > 180_000_000
            ? null
            : new Position(latitude / 1e6, longitude / 1e6);

    /// <summary>Reads "latitude, longitude" in degrees, as map apps show it: "12.3456, -98.7654".</summary>
    public static Position? TryParse(string? text)
    {
        var parts = (text ?? "").Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude)
            && Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180 && (latitude, longitude) != (0, 0)
                ? new Position(Math.Round(latitude, 6), Math.Round(longitude, 6))
                : null;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Latitude:0.####}, {Longitude:0.####}");
}

public sealed record Node(string PublicKey, NodeType Type, string Name, Position? Position = null);

/// <summary>An over-the-air MeshCore packet (see Packet::readFrom in the firmware).</summary>
public sealed record Packet(int RouteType, int PayloadType, int HashSize, int Hops, byte[] Path, byte[] Payload)
{
    private const int PayloadAdvert = 4;

    /// <summary>The same for every radio that hears this very transmission.</summary>
    public Guid Transmission { get; private init; }

    /// <summary>The same for every repeat of a packet, whichever path it took.</summary>
    public Guid Content { get; private init; }

    public bool IsGroupText => PayloadType == 5;

    public bool IsFlood => RouteType is 0 or 1;

    public static Packet? TryParse(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 2) return null;
        var route = raw[0] & 0x03;
        var type = (raw[0] >> 2) & 0x0F;
        var i = route is 0 or 3 ? 5 : 1; // transport routes carry 4 bytes of codes
        if (i >= raw.Length) return null;

        var pathLen = raw[i++];
        var hashSize = (pathLen >> 6) + 1;
        var hops = pathLen & 63;
        var bytes = hashSize * hops;
        if (hashSize > 3 || bytes > 64 || i + bytes >= raw.Length) return null;

        return new Packet(route, type, hashSize, hops, raw.Slice(i, bytes).ToArray(), raw[(i + bytes)..].ToArray())
        {
            Transmission = Fingerprint(raw),
            Content = Fingerprint([(byte)type, .. raw[(i + bytes)..]]),
        };
    }

    private static Guid Fingerprint(ReadOnlySpan<byte> bytes) => new(SHA256.HashData(bytes).AsSpan(0, 16));

    /// <summary>The router IDs in the path, in order.</summary>
    public IReadOnlyList<string> PathIds() => Path.Chunk(HashSize).Select(Convert.ToHexStringLower).ToList();

    /// <summary>The node described by an advert packet (signature is not verified).</summary>
    public Node? TryReadAdvert()
    {
        const int appData = 32 + 4 + 64; // public key, timestamp, signature
        if (PayloadType != PayloadAdvert || Payload.Length <= appData) return null;

        var flags = Payload[appData];
        var i = appData + 1;
        Position? position = null;
        if ((flags & 0x10) != 0)
        {
            if (i + 8 <= Payload.Length)
                position = Position.From(BitConverter.ToInt32(Payload, i), BitConverter.ToInt32(Payload, i + 4));
            i += 8;
        }
        if ((flags & 0x20) != 0) i += 2;
        if ((flags & 0x40) != 0) i += 2;
        var name = (flags & 0x80) != 0 && i < Payload.Length
            ? Encoding.UTF8.GetString(Payload, i, Payload.Length - i).TrimEnd('\0')
            : "";

        return new Node(Convert.ToHexStringLower(Payload, 0, 32), (NodeType)(flags & 0x0F), name, position);
    }

    /// <summary>
    /// ID of the router whose transmission was actually received, or null if the packet does not tell.
    /// Signal readings only describe that final hop.
    /// </summary>
    public string? Transmitter()
    {
        // A flood path grows at each repeater, so its last entry is who we heard.
        // A direct path lists the hops still to come, so it says nothing about the sender.
        if (Hops > 0)
            return IsFlood ? Convert.ToHexStringLower(Path.AsSpan(Path.Length - HashSize)) : null;

        // No hops: an advert from a router means we heard that router itself.
        return TryReadAdvert() is { Type: NodeType.Repeater or NodeType.Room } node
            ? node.PublicKey[..(Math.Max(HashSize, 2) * 2)]
            : null;
    }
}
