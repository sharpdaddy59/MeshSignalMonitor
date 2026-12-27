namespace MeshSignalMonitor.Tests;

public class MeshViewTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    private static Reception Heard(int minute, string router, double snr = 5) => new(Start.AddMinutes(minute), "A", snr, -90,
        Packet.TryParse(Convert.FromHexString($"15{(router.Length == 2 ? "01" : "41")}{router}00"))!);

    private static MeshView View(IEnumerable<Reception> heard, params Node[] nodes)
    {
        var list = heard.OrderBy(r => r.Time).ToList();
        return new MeshView(new Snapshot(list, nodes, [], 0, [new Listening(Start, list[^1].Time)], []), list[^1].Time);
    }

    private static IEnumerable<Reception> Many(int from, int count, string router, double snr = 5) =>
        Enumerable.Range(from, count).Select(m => Heard(m, router, snr));

    [Fact]
    public void ShortIdJoinsTheOnlyRouterItFits()
    {
        var router = Assert.Single(View([Heard(0, "9a74"), Heard(1, "9a")]).Routers);
        Assert.Equal(("9a74", 2, 1), (router.Id, router.Receptions.Count, router.ShortIdPackets));
    }

    [Fact]
    public void ShortIdStaysApartWhenTwoRoutersFit()
    {
        var view = View([Heard(0, "6186"), Heard(1, "61b8"), Heard(2, "61")],
            new Node("6186aa", NodeType.Repeater, "A"), new Node("61b8aa", NodeType.Repeater, "B"));
        Assert.Equal(3, view.Routers.Count);
        Assert.Equal(Health.Unclear, view.Routers.Single(r => r.Id == "61").Health);
        Assert.Equal("61", view.NameOf("61"));
    }

    [Fact]
    public void FeedersAreGroupedByNameWhateverTheIdLength()
    {
        Reception Path(string hex) => new(Start, "A", 5, -90, Packet.TryParse(Convert.FromHexString(hex))!);
        var view = View([Path("1542" + "aabb9a74" + "00"), Path("1502" + "aa9a" + "00"), Path("1541" + "9a74" + "00")],
            new Node("aabbcc", NodeType.Repeater, "Hill"));
        Assert.Equal([("Hill", 2), (null, 1)], view.Feeders(Assert.Single(view.Routers)));
    }

    [Fact]
    public void SeveralPagesCanLookUpNamesAtOnce()
    {
        var nodes = Enumerable.Range(0, 2000).Select(i => new Node($"{i:x4}ff", NodeType.Repeater, $"R{i}")).ToArray();
        for (var round = 0; round < 10; round++)
        {
            var view = View([Heard(0, "9a74")], nodes);
            Parallel.For(0, 4000, i => Assert.Equal($"R{i % 2000}", view.NameOf($"{i % 2000:x4}")));
        }
    }

    [Fact]
    public void FewPacketsMeansStillLearning() =>
        Assert.Equal(Health.Learning, View(Many(0, 10, "9a74")).Routers[0].Health);

    [Fact]
    public void SteadyRouterIsNormalEvenWhenWeak() =>
        Assert.Equal(Health.Normal, View(Many(0, 60, "9a74", -8)).Routers[0].Health);

    [Fact]
    public void DropAgainstItsOwnPastIsFading() =>
        Assert.Equal(Health.Fading, View(Many(0, 50, "9a74", 9).Concat(Many(50, 10, "9a74", 2))).Routers[0].Health);

    [Fact]
    public void RouterMissingWhileOthersAreHeardIsQuiet()
    {
        var view = View(Many(0, 40, "9a74").Concat(Many(0, 100, "038d")));
        Assert.Equal(Health.Quiet, view.Routers.Single(r => r.Id == "9a74").Health);
        Assert.Equal(Health.Normal, view.Routers.Single(r => r.Id == "038d").Health);
    }

    [Fact]
    public void ListeningIsSplitByHourOfDay()
    {
        var data = new Snapshot([], [], [], 0, [new Listening(Start.AddMinutes(30), Start.AddMinutes(90))], []);
        var hours = new MeshView(data, Start.AddHours(2)).ListeningByHour();
        Assert.Equal((0.5, 0.5, 1.0), (hours[8], hours[9], hours.Sum()));
    }

    [Fact]
    public void ChannelsAreListedBeforeTheyHaveMessages()
    {
        using var recorder = new Recorder(Directory.CreateTempSubdirectory("msm-test-").FullName);
        Assert.Equal(["Public"], recorder.Snapshot().Channels);
        recorder.SetChannel(0, "Public", Channel.Public.Key);
        recorder.SetChannel(1, "#wardriving", new byte[16]);
        recorder.SetChannel(2, "", new byte[16]);
        Assert.Equal(["Public", "#wardriving"], recorder.Snapshot().Channels);
    }

    [Fact]
    public void ListeningTimesSurviveRestart()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        using (var first = new Recorder(folder))
        {
            first.MarkListening(Start);
            first.MarkListening(Start.AddSeconds(60));
            first.MarkListening(Start.AddHours(1));
            first.Save();
        }
        using var second = new Recorder(folder);
        Assert.Equal([new Listening(Start, Start.AddSeconds(60)), new Listening(Start.AddHours(1), Start.AddHours(1))],
            second.Snapshot().Listening);
    }
}
