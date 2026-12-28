namespace MeshSignalMonitor.Tests;

public class TestPlanTests
{
    private static readonly TestPlan Plan = new(["A", "B"], "#test", 2, 5);

    private static string NewPath() => Path.Combine(Directory.CreateTempSubdirectory("msm-test-").FullName, "tests.json");

    private static SentMessage Sent(string radio, string text) =>
        new(DateTimeOffset.Now, radio, new GroupText("#test", DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), radio, text), 1);

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Theory]
    [InlineData("#test", 15, 2, true)]
    [InlineData("#test", 16, 2, false)]
    [InlineData("#test", int.MaxValue, 2, false)]
    [InlineData("#test", 0, 2, false)]
    [InlineData("#test", 5, 1, false)]
    [InlineData("#test", 5, 241, false)]
    [InlineData("", 5, 5, false)]
    [InlineData("Public", 5, 5, false)]
    [InlineData(" public", 5, 5, false)]
    public void LimitsAreKept(string channel, int count, int minutes, bool ok) =>
        Assert.Equal(ok, (Plan with { Channel = channel, Count = count, Minutes = minutes }).Problem() is null);

    [Fact]
    public async Task RadiosTakeTurnsAndAFailureIsNotFatal()
    {
        var sent = new List<string>();
        var waits = new List<TimeSpan>();
        var path = NewPath();
        await using var runner = new TestRunner(path, (_, _) => true, (radio, _, text) =>
        {
            sent.Add(radio + ":" + text);
            return sent.Count == 2 ? throw new IOException("gone") : Task.FromResult(Sent(radio, text));
        }, (time, _) => { waits.Add(time); return Task.CompletedTask; });

        Assert.Null(runner.Start(Plan));
        await WaitFor(() => runner.Current is null);
        Assert.Equal(["A:T1 A1/2", "B:T1 B1/2", "A:T1 A2/2", "B:T1 B2/2"], sent);
        Assert.Equal(3, waits.Count);
        Assert.All(waits, w => Assert.InRange(w.TotalMinutes, 4.9, 5));

        // The same after a restart.
        await using var reopened = new TestRunner(path, (_, _) => true, null!, null!);
        var run = Assert.Single(reopened.Runs);
        Assert.Equal(TestState.Finished, run.State);
        Assert.Equal("gone", run.Shots[1].Error);
        Assert.Equal(runner.Runs[0].Shots[0], run.Shots[0]);
    }

    [Fact]
    public async Task StoppingSendsNoMore()
    {
        var sent = 0;
        await using var runner = new TestRunner(NewPath(), (_, _) => true,
            (radio, _, text) => { sent++; return Task.FromResult(Sent(radio, text)); }, Task.Delay);
        Assert.Null(runner.Start(Plan));
        await WaitFor(() => runner.Runs[^1].Shots.Count == 1);
        Assert.NotNull(runner.Start(Plan)); // one at a time
        runner.Stop();
        await WaitFor(() => runner.Current is null);
        Assert.Equal((1, TestState.Stopped), (sent, runner.Runs[^1].State));
    }

    [Fact]
    public async Task ClosingInterruptsAndARestartNeverResumes()
    {
        var path = NewPath();
        var runner = new TestRunner(path, (_, _) => true, (radio, _, text) => Task.FromResult(Sent(radio, text)), Task.Delay);
        runner.Start(Plan);
        await WaitFor(() => runner.Runs[^1].Shots.Count == 1);
        await Task.Delay(100); // let it finish writing
        var crashed = NewPath();
        File.Copy(path, crashed); // still says it is running, as after a crash
        await runner.DisposeAsync();

        foreach (var file in new[] { path, crashed })
        {
            await using var again = new TestRunner(file, (_, _) => true, (_, _, _) => throw new InvalidOperationException("resumed"), Task.Delay);
            Assert.Null(again.Current);
            Assert.Equal(TestState.Interrupted, Assert.Single(again.Runs).State);
        }
    }

    [Fact]
    public void RadioMustBeReady()
    {
        var runner = new TestRunner(NewPath(), (radio, _) => radio == "A", null!, null!);
        Assert.Contains("B", runner.Start(Plan));
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public void ResultsLeaveOutWhatWasNotSentOrIsTooRecent()
    {
        var now = DateTimeOffset.Now;
        TestShot Shot(string label, double age, bool sent = true) =>
            new(now.AddSeconds(-age), "A", label, sent ? Sent("A", label) : null, sent ? null : "gone");
        Reception Copy(string path) =>
            new(now, "A", 5, -90, Packet.TryParse(Convert.FromHexString($"15{path.Length / 2:x2}{path}00112233"))!);
        Exchange Message(string label, params Reception[] copies) => new(Sent("A", label).Text, now, copies, null);
        var run = new TestRun(1, now, new TestPlan(["A"], "#test", 5, 2), TestState.Running,
            [Shot("1", 300), Shot("2", 200), Shot("3", 100, sent: false), Shot("4", 90), Shot("5", 5)]);
        var messages = new[] { Message("1", Copy("e5a1"), Copy("29")), Message("2", Copy("e5")) }.ToDictionary(m => m.Text);

        var result = TestResult.Of(run, messages, id => id, now);
        Assert.Equal([ShotOutcome.PickedUp, ShotOutcome.PickedUp, ShotOutcome.NotCounted, ShotOutcome.NoRepeats, ShotOutcome.Waiting],
            result.Shots.Select(s => s.Outcome));
        var radio = Assert.Single(result.Radios);
        Assert.Equal((3, 1, 2, 1, "1-byte"), (radio.Counted, radio.NotCounted, radio.PickedUp, radio.WentFurther, radio.IdSizes));
        Assert.Equal([2, 1, 0, 0, 0], result.Shots.Select(s => s.Hops));
        Assert.Equal([("e5", 2), ("29", 1)], radio.FirstRouters);
    }

    [Fact]
    public void SharedIdNamesTheRoutersItMayBe()
    {
        Reception Heard(string id) => new(DateTimeOffset.Now, "A", 5, -90, Packet.TryParse(Convert.FromHexString($"0941{id}01"))!);
        Node Router(string key, string name) => new(key.PadRight(64, '0'), NodeType.Repeater, name);
        var names = new RouterNames(new Snapshot([Heard("e501"), Heard("e502"), Heard("a1b2")],
            [Router("e501", "Near"), Router("e502", "Far"), Router("e5ff", "Never heard"), Router("a1b2", "Main")], [], 0, [], []));
        Assert.Equal("e5 (Far or Near?)", names.Describe("e5"));
        Assert.Equal("Main", names.Describe("a1b2"));
        Assert.Equal("77", names.Describe("77"));
    }
}
