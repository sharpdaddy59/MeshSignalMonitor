namespace MeshSignalMonitor.Tests;

public class PingTests
{
    private const uint Tag = 0x11223344;
    private static readonly DateTimeOffset Time = new(2026, 3, 1, 12, 0, 0, TimeSpan.FromHours(-6));

    private static string NewFolder() => Directory.CreateTempSubdirectory("msm-ping-").FullName;

    /// <summary>An answer as the radio hands it over: heard here at 5 dB and -90 dBm, heard there at -2.5 dB.</summary>
    private static byte[] Reply(uint tag, byte type = 0x92, params byte[] key) =>
        [0x8E, 20, unchecked((byte)-90), 0, type, unchecked((byte)-10), .. BitConverter.GetBytes(tag), .. key.Length > 0 ? key : [0xa1, 0xb2, 0xc3, 0xd4, 0xe5, 0xf6, 0x07, 0x18]];

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public void RequestAsksRepeatersForShortAnswers() =>
        Assert.Equal([55, 0x81, 0x04, 0x44, 0x33, 0x22, 0x11], Ping.Request(Tag));

    [Fact]
    public void ReplyGivesTheSignalBothWays()
    {
        var reply = Ping.TryReadReply(Reply(Tag), Tag);
        Assert.Equal(new PingReply("a1b2c3d4e5f60718", -2.5, 5, -90), reply);
    }

    [Fact]
    public void OtherFramesAreNotReplies()
    {
        Assert.Null(Ping.TryReadReply(Reply(Tag + 1), Tag)); // an answer to someone else's ping
        Assert.Null(Ping.TryReadReply(Reply(Tag, type: 0x81), Tag)); // someone else's request
        Assert.Null(Ping.TryReadReply(Reply(Tag)[..12], Tag));
        Assert.Null(Ping.TryReadReply([0x88, .. Reply(Tag)[1..]], Tag));
        Assert.Null(Ping.TryReadReply([], Tag));
    }

    [Fact]
    public void PingsAreKeptAcrossRestarts()
    {
        var folder = NewFolder();
        var answered = new Ping(Time, "A", [new("a1b2c3d4e5f60718", -2.5, 5, -90), new("0102030405060708", -11.25, 1.5, -104)]);
        var silent = new Ping(Time.AddMinutes(1), "A", []);
        using (var recorder = new Recorder(folder, "A"))
        {
            recorder.RecordPing(answered);
            recorder.RecordPing(silent);
            Check(recorder.Snapshot());
        }
        Assert.StartsWith(Ping.CsvHeader + "\n", File.ReadAllText(Path.Combine(folder, "pings.csv")));
        using var reopened = new Recorder(folder, "A");
        Check(reopened.Snapshot());
        Assert.Equal([silent.Time], reopened.Snapshot().Within(Time.AddSeconds(30), Time.AddHours(1)).Pings.Select(p => p.Time));

        void Check(Snapshot data)
        {
            Assert.Equal(2, data.Pings.Count);
            Assert.Equal((answered.Time, "A"), (data.Pings[0].Time, data.Pings[0].Radio));
            Assert.Equal(answered.Replies, data.Pings[0].Replies);
            Assert.Empty(data.Pings[1].Replies);
        }
    }

    [Fact]
    public void RadiosTogetherShowAllTheirPings()
    {
        using var a = new Recorder(NewFolder(), "A");
        using var b = new Recorder(NewFolder(), "B");
        a.RecordPing(new Ping(Time.AddMinutes(1), "A", []));
        b.RecordPing(new Ping(Time, "B", []));
        Assert.Equal(["B", "A"], Merge.Combine([a.Snapshot(), b.Snapshot()]).Pings.Select(p => p.Radio));
    }

    [Theory]
    [InlineData(30, 1, true)]
    [InlineData(31, 1, false)]
    [InlineData(0, 1, false)]
    [InlineData(5, 0, false)]
    [InlineData(5, 241, false)]
    public void PingTestsHaveTheirOwnLimitsAndNeedNoChannel(int count, int minutes, bool ok) =>
        Assert.Equal(ok, new TestPlan(["A", "B"], "", count, minutes, TestKind.Pings).Problem() is null);

    [Fact]
    public async Task PingTestTakesTurnsAndKeepsTheAnswers()
    {
        var path = Path.Combine(NewFolder(), "tests.json");
        var asked = new List<string>();
        await using var runner = new TestRunner(path, (_, _) => false, null!, (_, _) => Task.CompletedTask, r => r != "C", radio =>
        {
            asked.Add(radio);
            return asked.Count == 2
                ? throw new IOException("gone")
                : Task.FromResult(new Ping(Time, radio, asked.Count == 3 ? [] : [new("a1b2c3d4e5f60718", -2.5, 5, -90)]));
        });

        Assert.Contains("C isn't ready", runner.Start(new TestPlan(["A", "C"], "", 2, 1, TestKind.Pings)));
        Assert.Null(runner.Start(new TestPlan(["A", "B"], "", 2, 1, TestKind.Pings)));
        await WaitFor(() => runner.Current is null);
        Assert.Equal(["A", "B", "A", "B"], asked);

        await using var reopened = new TestRunner(path, (_, _) => true, null!, null!);
        var run = Assert.Single(reopened.Runs);
        Assert.Equal((TestState.Finished, TestKind.Pings), (run.State, run.Plan.Kind));
        Assert.Equal(new PingReply("a1b2c3d4e5f60718", -2.5, 5, -90), Assert.Single(run.Shots[0].Ping!.Replies));
        Assert.Equal("gone", run.Shots[1].Error);
        Assert.Null(run.Shots[1].Ping);

        var result = PingSummary.Of(run);
        Assert.Equal(("A", 2, 0, 1), (result[0].Radio, result[0].Counted, result[0].NotCounted, result[0].Answered));
        Assert.Equal(new PingRouter("a1b2c3d4e5f60718", 1, -2.5, 5), Assert.Single(result[0].Routers));
        Assert.Equal(("B", 1, 1, 1), (result[1].Radio, result[1].Counted, result[1].NotCounted, result[1].Answered));
    }

    [Fact]
    public void SummaryGivesTheTypicalSignalForEachRepeater()
    {
        Ping Of(params (string Id, double HeardUs)[] replies) => new(Time, "A", replies.Select(r => new PingReply(r.Id, r.HeardUs, r.HeardUs + 10, -100)).ToList());
        var shots = new[] { Of(("aa", 1), ("bb", -8)), Of(("aa", 3)), Of(("aa", 9), ("bb", -4)), Of() }
            .Select((p, i) => new TestShot(Time, "A", $"T1 A{i + 1}/4", null, null, p)).ToList();
        var only = Assert.Single(PingSummary.Of(new TestRun(1, Time, new TestPlan(["A"], "", 4, 1, TestKind.Pings), TestState.Finished, shots)));
        Assert.Equal((4, 3), (only.Counted, only.Answered));
        Assert.Equal([new PingRouter("aa", 3, 3, 13), new PingRouter("bb", 2, -6, 4)], only.Routers);
    }

    [Fact]
    public async Task TestsSavedBeforePingsExistedStillLoad()
    {
        var path = Path.Combine(NewFolder(), "tests.json");
        File.WriteAllText(path, """
            [{"Number":1,"Started":"2026-03-01T12:00:00-06:00","Plan":{"Radios":["A"],"Channel":"#test","Count":1,"Minutes":5,"Total":1,"Duration":"00:00:00"},
              "State":1,"Shots":[{"Time":"2026-03-01T12:00:00-06:00","Radio":"A","Label":"T1 A1/1","Sent":null,"Error":"gone"}]}]
            """);
        await using var runner = new TestRunner(path, (_, _) => true, null!, null!);
        var run = Assert.Single(runner.Runs);
        Assert.Equal(TestKind.Messages, run.Plan.Kind);
        Assert.Null(run.Shots[0].Ping);
    }
}
