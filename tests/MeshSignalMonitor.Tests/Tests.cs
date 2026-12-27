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

    [Fact]
    public void FormulaNamesAreDefused() => Assert.Equal("\"'=1+1\"", Summary.Field("=1+1"));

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
