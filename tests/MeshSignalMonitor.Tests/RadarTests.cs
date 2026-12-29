namespace MeshSignalMonitor.Tests;

public class RadarTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static readonly Position Home = new(10, 20);

    private static Node Router(string id, string name, Position? at) => new(id.PadRight(64, '0'), NodeType.Repeater, name, at);

    /// <summary>A flood packet whose path is the given 1-byte router IDs.</summary>
    private static Reception Heard(double minute, string content, double snr, params string[] path) =>
        new(Start.AddMinutes(minute), "A", snr, -90,
            Packet.TryParse(Convert.FromHexString($"09{path.Length:x2}{string.Concat(path)}{content}"))!);

    private static MeshView View(Reception[] heard, params Node[] nodes) =>
        new(new Snapshot(heard, nodes, [], 0, [], []), Start.AddHours(1));

    [Fact]
    public void DistanceAndDirectionAreRight()
    {
        Assert.Equal(111.2, Geo.Km(new Position(0, 0), new Position(1, 0)), 1);
        Assert.Equal(111.2, Geo.Km(new Position(0, 179.5), new Position(0, -179.5)), 1); // across the date line
        Assert.Equal(0, Geo.Bearing(Home, new Position(11, 20)), 3);
        Assert.Equal(90, Geo.Bearing(new Position(0, 20), new Position(0, 21)), 3);
        Assert.Equal(180, Geo.Bearing(Home, new Position(9, 20)), 3);
        Assert.Equal(270, Geo.Bearing(new Position(0, 20), new Position(0, 19)), 3);
        Assert.Equal(["N", "NE", "W", "N"], new[] { 10.0, 50, 265, 350 }.Select(Geo.Compass));
    }

    [Theory]
    [InlineData("12.3456, -98.7654", 12.3456, -98.7654)]
    [InlineData(" 12.3456   -98.7654 ", 12.3456, -98.7654)]
    [InlineData("-45;170", -45, 170)]
    public void TypedPositionIsRead(string text, double latitude, double longitude) =>
        Assert.Equal(new Position(latitude, longitude), Position.TryParse(text));

    [Theory]
    [InlineData("")]
    [InlineData("12.3")]
    [InlineData("north, west")]
    [InlineData("91, 0")]
    [InlineData("0, 181")]
    [InlineData("0, 0")]
    [InlineData("1, 2, 3")]
    public void BadTypedPositionIsRefused(string text) => Assert.Null(Position.TryParse(text));

    [Fact]
    public void ShortIdThatFitsSeveralIsPlacedAtTheNearest()
    {
        var places = new Places(
        [
            Router("a1b2", "Far", new Position(12, 20)), Router("a1c3", "Near", new Position(10.1, 20)),
            Router("a1d4", "Nowhere", null), Router("b5", "Only", new Position(10, 21)),
            new Node("a1e5".PadRight(64, '0'), NodeType.Chat, "Phone", new Position(10, 20)),
        ], Home);

        Assert.Equal(("Near", 3, true), places.Find("a1") is { } p ? (p.Node.Name, p.Fits, p.Guess) : default);
        Assert.Equal(("Far", 1, false), places.Find("a1b2") is { } q ? (q.Node.Name, q.Fits, q.Guess) : default);
        Assert.Equal(90, places.Find("b5")!.Bearing, 0);
        Assert.Null(places.Find("a1d4"));
        Assert.Null(places.Find("ff"));
    }

    [Fact]
    public void RadarShowsWhoWasHeardAndWhoPickedUpMessages()
    {
        var text = new GroupText("#test", Start, "Me", "hello");
        var copy = Heard(5, "01", 2, "c7", "a1"); // our message, picked up by c7 and passed on by a1
        var data = new Snapshot(
            [Heard(1, "aa", 4, "a1"), Heard(2, "bb", 8, "a1"), copy, Heard(6, "cc", 1, "e9")],
            [Router("a1", "Hill", new Position(10.5, 20)), Router("c7", "Tower", new Position(10, 20.5)), Router("e9", "Mystery", null)],
            [new ChannelMessage(text, [copy])], 0, [], [])
        {
            Sent = [new SentMessage(Start.AddMinutes(5), "A", text, 1), new SentMessage(Start.AddMinutes(9), "A", text with { Text = "lost" }, 1)],
        };

        var radar = Radar.Of(new MeshView(data, Start.AddHours(1)), Home);

        Assert.Equal(2, radar.Sent);
        Assert.Equal(["Tower", "Hill"], radar.Points.Select(p => p.Name)); // nearest first
        var (tower, hill) = (radar.Points[0], radar.Points[1]);
        Assert.Equal((null, 0, 1, null), (tower.Id, tower.Heard.Count, tower.PickedUp, tower.Snr));
        Assert.Equal(("a1", 3, 0, 4.0), (hill.Id, hill.Heard.Count, hill.PickedUp, hill.Snr));
        Assert.Equal([new Unplaced("e9", "Mystery", 1, 0)], radar.Unplaced);
    }

    [Fact]
    public void RouterKnownByTwoIdsIsDrawnOnce()
    {
        // Heard under its long ID and, where another router fits too, under a short one.
        var radar = Radar.Of(View(
            [Heard(1, "aa", 4, "a1"), new Reception(Start.AddMinutes(2), "A", 6, -90, Packet.TryParse(Convert.FromHexString("0941a1b2bb"))!)],
            Router("a1b2", "Hill", new Position(10.5, 20)), Router("a1c3", "Dale", new Position(15, 20))), Home);

        var hill = Assert.Single(radar.Points);
        Assert.Equal(("Hill", "a1b2", 2, false), (hill.Name, hill.Id, hill.Heard.Count, hill.Place.Guess));
    }

    [Fact]
    public void OneRadioIsPlacedByWhatAllRadiosKnow()
    {
        // This radio only knows the far router that fits the ID. Another radio knows a near one too.
        var far = Router("a1b2", "Far", new Position(12, 20));
        var near = Router("a1c3", "Near", new Position(10.1, 20));
        var mine = View([Heard(1, "aa", 4, "a1")], far);

        Assert.Equal(("Far", false), (Radar.Of(mine, Home).Points[0].Name, Radar.Of(mine, Home).Points[0].Place.Guess));
        var point = Assert.Single(Radar.Of(mine, Home, [far, near]).Points);
        Assert.Equal(("Near", true), (point.Name, point.Place.Guess));
    }

    [Fact]
    public void CombinedRadiosKeepAPositionOnlyOneOfThemKnows()
    {
        var a = new Snapshot([], [Router("a1b2", "Hill", null), Router("c3", "Dale", new Position(1, 2))], [], 0, [], []);
        var b = new Snapshot([], [Router("a1b2", "Hill", new Position(3, 4)), Router("c3", "Dale", null)], [], 0, [], []);
        Assert.Equal([new Position(3, 4), new Position(1, 2)], Merge.Combine([a, b]).Nodes.Select(n => n.Position!.Value));
    }

    [Fact]
    public void ShortIdsThatFitSeveralRoutersAreMarkedAsUnsure()
    {
        GroupText Text(string text) => new("#test", Start, "Me", text);
        var first = Heard(5, "01", 2, "a1");                                                                          // short ID: Hill or Dale
        var second = new Reception(Start.AddMinutes(6), "A", 3, -90, Packet.TryParse(Convert.FromHexString("0941a1b202"))!); // Hill in full
        var third = Heard(7, "03", 1, "c7");                                                                          // short, but fits Tower only
        var data = new Snapshot([first, second, third],
            [Router("a1b2", "Hill", new Position(10.5, 20)), Router("a1c3", "Dale", new Position(15, 20)), Router("c7", "Tower", new Position(10, 20.5))],
            [new ChannelMessage(Text("one"), [first]), new ChannelMessage(Text("two"), [second]), new ChannelMessage(Text("three"), [third])], 0, [], [])
        {
            Sent = [.. new[] { "one", "two", "three" }.Select(t => new SentMessage(Start.AddMinutes(5), "A", Text(t), 1))],
        };

        var points = Radar.Of(new MeshView(data, Start.AddHours(1)), Home).Points.ToDictionary(p => p.Name);

        var hill = points["Hill"];
        Assert.Equal((2, 1, 2, 1), (hill.Heard.Count, hill.UnsureHeard, hill.PickedUp, hill.UnsurePickedUp));
        Assert.False(hill.Guess || hill.PickedUpIsGuess);
        var tower = points["Tower"];
        Assert.Equal((1, 0, false), (tower.PickedUp, tower.UnsurePickedUp, tower.Guess));
    }

    [Fact]
    public void RouterOnlyEverSeenByShortIdIsAGuessThroughout()
    {
        var text = new GroupText("#test", Start, "Me", "one");
        var copy = Heard(5, "01", 2, "a1");
        var data = new Snapshot([copy], [Router("a1b2", "Hill", new Position(10.5, 20)), Router("a1c3", "Dale", new Position(15, 20))],
            [new ChannelMessage(text, [copy])], 0, [], []) { Sent = [new SentMessage(Start.AddMinutes(5), "A", text, 1)] };

        var hill = Assert.Single(Radar.Of(new MeshView(data, Start.AddHours(1)), Home).Points);
        Assert.Equal(("Hill", true, true), (hill.Name, hill.Guess, hill.PickedUpIsGuess));
    }

    [Fact]
    public void RangeIgnoresTheOddFarOne()
    {
        Assert.Equal(20, Radar.Range([3, 4, 5, 6, 7, 8, 9, 12, 14, 900]));
        Assert.Equal(1000, Radar.Range([3, 900]));
        Assert.Equal(1, Radar.Range([0.2]));
        Assert.True(Radar.Range([]) > 0);
    }

    [Fact]
    public void RadioPositionIsRememberedAndTheUsersWins()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        var store = new RadioStore(folder);
        var name = store.GetOrAdd("Radio1").Name;
        store.SetPosition(name, new Position(1, 2), onlyIfUnknown: true); // as the radio tells
        store.SetPosition(name, new Position(3, 4));                      // as the user types
        store.SetPosition(name, new Position(1, 2), onlyIfUnknown: true);

        Assert.Equal(new Position(3, 4), Assert.Single(new RadioStore(folder).Radios).Position);
    }

    [Fact]
    public void RadiosFileFromBeforePositionsStillLoads()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        File.WriteAllText(Path.Combine(folder, "radios.json"), """[{ "Name": "Radio1", "Folder": ".", "Connect": true }]""");
        Assert.Equal(new KnownRadio("Radio1", ".", true), Assert.Single(new RadioStore(folder).Radios));
    }

    [Fact]
    public void RadiosOwnPositionIsRead()
    {
        byte[] frame = [5, 1, 20, 22, .. new byte[32], .. BitConverter.GetBytes(12_345_678), .. BitConverter.GetBytes(-98_765_432), .. new byte[14], .. "Me"u8];
        Assert.Equal(new Position(12.345678, -98.765432), BleRadio.ReadPosition(frame));
        Assert.Equal("Me", BleRadio.ReadSender(frame));
        Assert.Null(BleRadio.ReadPosition([5, 1, 20, 22, .. new byte[56]]));
    }
}
