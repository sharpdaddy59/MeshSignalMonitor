using System.Text;

namespace MeshSignalMonitor.Tests;

public class PositionTests
{
    private static readonly string Key = "870e" + new string('a', 60);
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>A zero-hop advert; null leaves the position out, as most radios do until it is set.</summary>
    private static byte[] Advert(string name, (int Lat, int Lon)? at = null) =>
    [
        0x12, 0x00,
        .. Convert.FromHexString(Key), .. new byte[4 + 64],
        (byte)(0x80 | (at is null ? 0 : 0x10) | (int)NodeType.Repeater),
        .. at is { } p ? [.. BitConverter.GetBytes(p.Lat), .. BitConverter.GetBytes(p.Lon)] : Array.Empty<byte>(),
        .. Encoding.UTF8.GetBytes(name),
    ];

    private static Node Read(byte[] advert) => Packet.TryParse(advert)!.TryReadAdvert()!;

    private static string Folder() => Directory.CreateTempSubdirectory("msm-test-").FullName;

    private static Node Only(Recorder recorder) => Assert.Single(recorder.Snapshot().Nodes);

    [Fact]
    public void AdvertPositionIsRead() =>
        Assert.Equal(new Node(Key, NodeType.Repeater, "Hill", new Position(12.345678, -98.765432)),
            Read(Advert("Hill", (12_345_678, -98_765_432))));

    [Fact]
    public void AdvertWithoutPositionHasNone() => Assert.Null(Read(Advert("Hill")).Position);

    [Theory]
    [InlineData(0, 0)]              // never set
    [InlineData(91_000_000, 0)]     // not on the globe
    [InlineData(0, -181_000_000)]
    public void UnsetOrImpossiblePositionIsLeftOut(int lat, int lon)
    {
        Assert.Null(Position.From(lat, lon));
        Assert.Equal("Hill", Read(Advert("Hill", (lat, lon))).Name);
    }

    [Fact]
    public void PositionSurvivesRestartAndOldFilesStillLoad()
    {
        var folder = Folder();
        var other = "11" + new string('b', 62);
        File.WriteAllText(Path.Combine(folder, "nodes.tsv"), $"{other}\tRepeater\tOld\n"); // as written before positions
        using (var first = new Recorder(folder))
        {
            first.Record(Start, 1, -100, Advert("Hill", (12_345_678, -98_765_432)));
            first.Save();
        }
        Assert.Equal([$"{other}\tRepeater\tOld", $"{Key}\tRepeater\tHill\t12.345678\t-98.765432"],
            File.ReadAllLines(Path.Combine(folder, "nodes.tsv")));

        File.Delete(Path.Combine(folder, "packets.csv")); // so the position can only come from nodes.tsv
        using var second = new Recorder(folder);
        Assert.Equal([null, new Position(12.345678, -98.765432)], second.Snapshot().Nodes.Select(n => n.Position));
    }

    [Fact]
    public void PositionsComeBackFromTheOldPacketLog()
    {
        var folder = Folder();
        using (var first = new Recorder(folder)) first.Record(Start, 1, -100, Advert("Hill", (1_000_000, 2_000_000)));
        File.WriteAllText(Path.Combine(folder, "nodes.tsv"), $"{Key}\tRepeater\tHill\n");

        using var second = new Recorder(folder);
        Assert.Equal(new Position(1, 2), Only(second).Position);
    }

    [Fact]
    public void NewerAdvertMovesTheNodeButOneWithoutPositionDoesNot()
    {
        using var recorder = new Recorder(Folder());
        recorder.Record(Start, 1, -100, Advert("Hill", (1_000_000, 2_000_000)));
        recorder.Record(Start.AddHours(1), 1, -100, Advert("Hill", (3_000_000, 4_000_000)));
        Assert.Equal(new Position(3, 4), Only(recorder).Position);

        recorder.Record(Start.AddHours(2), 1, -100, Advert("Hill 2"));
        Assert.Equal(new Node(Key, NodeType.Repeater, "Hill 2", new Position(3, 4)), Only(recorder));
    }

    [Fact]
    public void ContactListFillsAGapButDoesNotOverrideWhatWasHeard()
    {
        using var recorder = new Recorder(Folder());
        recorder.Learn(new Node(Key, NodeType.Repeater, "Hill", new Position(1, 2)));
        Assert.Equal(new Position(1, 2), Only(recorder).Position);

        recorder.Record(Start, 1, -100, Advert("Hill", (3_000_000, 4_000_000)));
        recorder.Learn(new Node(Key, NodeType.Repeater, "Hill", new Position(1, 2)));
        Assert.Equal(new Position(3, 4), Only(recorder).Position);
    }
}
