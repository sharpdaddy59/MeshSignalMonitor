namespace MeshSignalMonitor.Tests;

public class RadiosTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    /// <summary>A packet with the given content, last repeated by the given router.</summary>
    private static Reception Heard(string radio, double minute, string router, string content, double snr = 5) =>
        new(Start.AddMinutes(minute), radio, snr, -90, Packet.TryParse(Convert.FromHexString($"0941{router}{content}"))!);

    private static Snapshot Data(double from, double to, params Reception[] heard) =>
        new(heard, [], [], 0, [new Listening(Start.AddMinutes(from), Start.AddMinutes(to))], []);

    [Fact]
    public void ComparisonCountsSharedAndMissed()
    {
        var a = Data(0, 60, Heard("A", 10, "9a74", "01", 8), Heard("A", 11, "038d", "01"), Heard("A", 12, "9a74", "02"));
        var b = Data(0, 60, Heard("B", 10.02, "9a74", "01", 2));
        var c = Merge.Compare([("A", a), ("B", b)], Start);

        Assert.Equal((3, 2, TimeSpan.FromHours(1)), (c.Transmissions, c.Packets, c.Together));
        Assert.Equal(new HeardBy("A", 3, 2, 2, 8), c.Radios[0]);
        Assert.Equal(new HeardBy("B", 1, 1, 0, 2), c.Radios[1]);
    }

    [Fact]
    public void TimeWhenOnlyOneListenedIsNotCounted()
    {
        var a = Data(0, 60, Heard("A", 10, "9a74", "01"), Heard("A", 40, "9a74", "02"));
        var b = Data(30, 90, Heard("B", 80, "9a74", "03"));
        var c = Merge.Compare([("A", a), ("B", b)], Start);
        Assert.Equal((1, TimeSpan.FromMinutes(30)), (c.Transmissions, c.Together));
        Assert.Equal(0, c.Radios[1].Transmissions);
    }

    [Fact]
    public void CombiningCountsATransmissionOnceAndKeepsTheBestSignal()
    {
        var all = Merge.Combine([Data(0, 60, Heard("A", 10, "9a74", "01", 2)), Data(30, 90, Heard("B", 10, "9a74", "01", 7), Heard("B", 50, "9a74", "01"))]);
        Assert.Equal([7.0, 5.0], all.Receptions.Select(r => r.Snr));
        Assert.Equal([new Listening(Start, Start.AddMinutes(90))], all.Listening);
    }

    [Fact]
    public void RadioWithoutTheKeyStillCountsAsHavingHeardTheMessage()
    {
        Reception Text(string radio) => new(Start, radio, 5, -90, Packet.TryParse(Convert.FromHexString("15419a74" + "d9aabb01"))!);
        var a = Data(0, 60, Text("A"));
        var decoded = a with { Messages = [new ChannelMessage(new GroupText("#x", Start, "Ann", "hi"), a.Receptions)] };
        var all = Merge.Combine([decoded, Data(0, 60, Text("B")) with { UnreadableMessages = 1 }]);
        Assert.Equal(["A", "B"], Assert.Single(all.Messages).Copies.Select(c => c.Radio));
        Assert.Equal(0, all.UnreadableMessages);
    }

    [Fact]
    public void ShortIdMeansTheSameRouterForEveryRadio()
    {
        var a = Data(0, 60, Heard("A", 1, "9a74", "01"));
        var shortOnly = new Reception(Start, "B", 5, -90, Packet.TryParse(Convert.FromHexString("09019a01"))!);
        var b = Data(0, 60, shortOnly);
        var names = new RouterNames(Merge.Combine([a, b]));
        Assert.Equal("9a74", Assert.Single(new MeshView(b, Start, names).Routers).Id);
    }

    [Fact]
    public void ExactNameWinsOverPartialOne()
    {
        string[] devices = ["MeshCore-Cardputer2", "MeshCore-Cardputer"];
        Assert.Equal("MeshCore-Cardputer", RadioScanner.Match(devices, d => d, "Cardputer"));
        Assert.Equal("MeshCore-Cardputer2", RadioScanner.Match(devices, d => d, "puter2"));
        Assert.Null(RadioScanner.Match(devices, d => d, "T114"));
    }

    [Fact]
    public void RecordedFolderIsKeptEvenWhenItIsTheDataFolderItself()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        File.WriteAllText(Path.Combine(folder, "radios.json"), """[{"Name":"First","Folder":".","Connect":true}]""");
        var store = new RadioStore(folder);
        Assert.Equal(Path.GetFullPath(folder), store.FolderOf(store.GetOrAdd("First")).TrimEnd('\\'));
    }

    [Fact]
    public void StoreKeepsRadiosApartAndRemembersThem()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        var store = new RadioStore(folder);
        Assert.Empty(store.Radios);
        Assert.Equal("radios/Cardputer2", store.GetOrAdd("MeshCore-Cardputer2").Folder);
        Assert.Equal("radios/______evil", store.GetOrAdd("../../evil").Folder);
        Assert.Equal("radios/______evil-2", store.GetOrAdd("..\\..\\evil").Folder);
        store.SetConnect("Cardputer2", true);

        var again = new RadioStore(folder);
        Assert.Equal(3, again.Radios.Count);
        Assert.True(again.GetOrAdd("cardputer2").Connect);
    }
}
