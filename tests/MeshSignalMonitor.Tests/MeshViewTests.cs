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
    public void MarginIsMeasuredFromTheWeakestSignalHeard()
    {
        var strongOnly = View([Heard(0, "a1b2", 4)]);
        Assert.Equal(-7.5, strongOnly.Floor); // nothing weak heard yet, so the fastest setting's limit
        Assert.Equal(0.5, strongOnly.Margin(2.5));

        var slowMesh = View([Heard(0, "a1b2", 4), Heard(1, "a1b2", -15)]);
        Assert.Equal(-15, slowMesh.Floor);
        Assert.Equal((0, 0.5, 1), (slowMesh.Margin(-15), slowMesh.Margin(-5), slowMesh.Margin(12)));
    }

    [Fact]
    public void ShortIdJoinsTheOnlyRouterItFits()
    {
        var router = Assert.Single(View([Heard(0, "a1b2"), Heard(1, "a1")]).Routers);
        Assert.Equal(("a1b2", 2, 1), (router.Id, router.Receptions.Count, router.ShortIdPackets));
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
        var view = View([Path("1542" + "aabba1b2" + "00"), Path("1502" + "aaa1" + "00"), Path("1541" + "a1b2" + "00")],
            new Node("aabbcc", NodeType.Repeater, "Hill"));
        Assert.Equal([("Hill", 2), (null, 1)], view.Feeders(Assert.Single(view.Routers)));
    }

    [Fact]
    public void SeveralPagesCanLookUpNamesAtOnce()
    {
        var nodes = Enumerable.Range(0, 2000).Select(i => new Node($"{i:x4}ff", NodeType.Repeater, $"R{i}")).ToArray();
        for (var round = 0; round < 10; round++)
        {
            var view = View([Heard(0, "a1b2")], nodes);
            Parallel.For(0, 4000, i => Assert.Equal($"R{i % 2000}", view.NameOf($"{i % 2000:x4}")));
        }
    }

    [Fact]
    public void FewPacketsMeansStillLearning() =>
        Assert.Equal(Health.Learning, View(Many(0, 10, "a1b2")).Routers[0].Health);

    [Fact]
    public void SteadyRouterIsNormalEvenWhenWeak() =>
        Assert.Equal(Health.Normal, View(Many(0, 60, "a1b2", -8)).Routers[0].Health);

    [Fact]
    public void DropAgainstItsOwnPastIsFading() =>
        Assert.Equal(Health.Fading, View(Many(0, 50, "a1b2", 9).Concat(Many(50, 10, "a1b2", 2))).Routers[0].Health);

    [Fact]
    public void AfterAMarkerRoutersAreJudgedByWhatCameSince()
    {
        var heard = Many(0, 50, "a1b2", 9).Concat(Many(50, 40, "a1b2", 2)).ToList();
        RouterView Since(int minute) => new MeshView(new Snapshot(heard, [], [], 0, [new Listening(Start, heard[^1].Time)], []),
            heard[^1].Time, null, minute < 0 ? default : Start.AddMinutes(minute)).Routers[0];

        Assert.Equal(Health.Fading, Since(-1).Health);
        Assert.Equal(Health.Normal, Since(50).Health); // weaker than before the marker, but steady since
        Assert.Equal(Health.Learning, Since(80).Health);
        Assert.Equal(90, Since(80).Receptions.Count);
    }

    [Fact]
    public void RouterMissingWhileOthersAreHeardIsQuiet()
    {
        var view = View(Many(0, 40, "a1b2").Concat(Many(0, 100, "c3d4")));
        Assert.Equal(Health.Quiet, view.Routers.Single(r => r.Id == "a1b2").Health);
        Assert.Equal(Health.Normal, view.Routers.Single(r => r.Id == "c3d4").Health);
    }

    [Fact]
    public void ListeningIsSplitByHourOfDay()
    {
        var data = new Snapshot([], [], [], 0, [new Listening(Start.AddMinutes(30), Start.AddMinutes(90))], []);
        var hours = new MeshView(data, Start.AddHours(2)).ListeningByHour();
        Assert.Equal((0.5, 0.5, 1.0), (hours[8], hours[9], hours.Sum()));
    }

    [Fact]
    public void HashtagChannelsAreRememberedWithoutTheRadio()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        using (var first = new Recorder(folder))
        {
            first.SetChannel(0, "#hikers", Channel.FromHashtag("#hikers")!.Key);
            first.SetChannel(1, "Family", new byte[16]);
            first.SetChannel(2, "#renamed", new byte[16]); // a private key under a hashtag name
            first.ChannelsLoaded();
        }
        Assert.Equal(["#hikers"], File.ReadAllLines(Path.Combine(folder, "channels.txt")));

        using var later = new Recorder(folder);
        Assert.Equal(["Public", "#hikers"], later.Snapshot().Channels);
        Assert.Empty(later.Sendable());
    }

    [Fact]
    public void ChannelsAreListedBeforeTheyHaveMessages()
    {
        using var recorder = new Recorder(Directory.CreateTempSubdirectory("msm-test-").FullName);
        Assert.Equal(["Public"], recorder.Snapshot().Channels);
        recorder.SetChannel(0, "Public", Channel.Public.Key);
        recorder.SetChannel(1, "#hikers", new byte[16]);
        recorder.SetChannel(2, "", new byte[16]);
        Assert.Equal(["Public", "#hikers"], recorder.Snapshot().Channels);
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
