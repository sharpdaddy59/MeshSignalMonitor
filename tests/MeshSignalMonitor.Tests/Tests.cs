using System.Security.Cryptography;
using System.Text;

namespace MeshSignalMonitor.Tests;

public class Tests
{
    private static readonly string Key = "870e" + new string('a', 60);

    private static byte[] Advert(byte header, NodeType type, string name) =>
    [
        header, 0x00,
        .. Convert.FromHexString(Key), .. new byte[4 + 64],
        (byte)(0x80 | (int)type), .. Encoding.UTF8.GetBytes(name),
    ];

    [Fact]
    public void FloodPacketCreditsLastHop() =>
        // flood group text, two 2-byte hops
        Assert.Equal("5b0e", Packet.TryParse(Convert.FromHexString("1542870e5b0e11"))!.Transmitter());

    [Fact]
    public void TransportCodesAreSkipped() =>
        Assert.Equal("5b0e", Packet.TryParse(Convert.FromHexString("14010203044" + "2870e5b0e11"))!.Transmitter());

    [Fact]
    public void DirectPacketIsNotCredited() =>
        Assert.Null(Packet.TryParse(Convert.FromHexString("1642870e5b0e11"))!.Transmitter());

    [Theory]
    [InlineData("")]
    [InlineData("15")]
    [InlineData("1542870e")]
    public void TruncatedPacketIsRejected(string hex) => Assert.Null(Packet.TryParse(Convert.FromHexString(hex)));

    [Fact]
    public void ZeroHopRouterAdvertCreditsTheRouter()
    {
        var packet = Packet.TryParse(Advert(0x12, NodeType.Repeater, "Hill"))!;
        Assert.Equal("870e", packet.Transmitter());
        Assert.Equal(new Node(Key, NodeType.Repeater, "Hill"), packet.TryReadAdvert());
    }

    [Fact]
    public void ZeroHopChatAdvertIsNotARouter() =>
        Assert.Null(Packet.TryParse(Advert(0x12, NodeType.Chat, "Phone"))!.Transmitter());

    [Fact]
    public void AmbiguousAndUnknownNamesAreMarked()
    {
        Node[] nodes = [new("870e11", NodeType.Repeater, "B"), new("870e22", NodeType.Room, "A")];
        Assert.Equal("ambiguous: A | B", Summary.NameFor("870e", nodes));
        Assert.Equal("unknown", Summary.NameFor("ffff", nodes));
    }

    [Theory]
    [InlineData("1.2.3", "v1.2.3")]
    [InlineData("1.2.3+abc123", "v1.2.3")]
    [InlineData("0.0.0-dev", "dev")]
    [InlineData(null, "dev")]
    public void VersionIsShownAsTheReleaseTag(string? built, string shown) => Assert.Equal(shown, AppVersion.Describe(built));

    [Fact]
    public void FormulaNamesAreDefused() => Assert.Equal("\"'=1+1\"", Summary.Field("=1+1"));

    private static byte[] GroupPacket(Channel channel, string text, params byte[] path)
    {
        var plain = new byte[(5 + Encoding.UTF8.GetByteCount(text) + 15) / 16 * 16];
        BitConverter.TryWriteBytes(plain, 1_800_000_000u);
        Encoding.UTF8.GetBytes(text, plain.AsSpan(5));
        using var aes = Aes.Create();
        aes.Key = channel.Key;
        var cipher = aes.EncryptEcb(plain, PaddingMode.None);
        var macKey = new byte[32];
        channel.Key.CopyTo(macKey, 0);
        return [0x15, (byte)(0x40 | path.Length / 2), .. path, channel.Hash, .. HMACSHA256.HashData(macKey, cipher)[..2], .. cipher];
    }

    [Fact]
    public void PublicChannelHashMatchesTheApp() => Assert.Equal(0x11, Channel.Public.Hash);

    [Fact]
    public void GroupMessageIsDecryptedOnlyWithTheRightKey()
    {
        var packet = Packet.TryParse(GroupPacket(Channel.Public, "Ann: hello: there"))!;
        var message = GroupText.TryDecrypt(packet, [Channel.Public])!;
        Assert.Equal(("Public", "Ann", "hello: there"), (message.Channel, message.Sender, message.Text));
        Assert.Null(GroupText.TryDecrypt(packet, [new Channel("other", new byte[16])]));
    }

    [Fact]
    public void RepeatedCopiesBecomeOneMessageRow()
    {
        var log = new MessageLog();
        Assert.True(log.Add(new Reception(DateTimeOffset.Now, "A", 1, -90, Packet.TryParse(GroupPacket(Channel.Public, "Ann: hi", 0x87, 0x0e))!)));
        Assert.False(log.Add(new Reception(DateTimeOffset.Now, "A", 3, -90, Packet.TryParse(GroupPacket(Channel.Public, "Ann: hi", 0x87, 0x0e, 0x5b, 0x0e))!)));

        var rows = log.ToCsv([Channel.Public]).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, rows.Length);
        Assert.EndsWith(",2,3.00,\"870e (SNR 1.00) | 870e>5b0e (SNR 3.00)\"", rows[1]);
    }

    [Fact]
    public void SummarySurvivesRestart()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        var raw = Convert.FromHexString("1542870e5b0e11");
        using (var first = new Recorder(folder)) first.Record(DateTimeOffset.Now, 2.0, -90, raw);
        using (var second = new Recorder(folder))
        {
            second.Record(DateTimeOffset.Now, -4.0, -110, raw);
            second.Save();
        }

        var row = File.ReadAllLines(Path.Combine(folder, "routers.csv"))[1];
        Assert.StartsWith("\"5b0e\",\"unknown\",2,-1.00,-4.00,2.00,-100.0,-110,-90,", row);
    }
}
