namespace MeshSignalMonitor.Tests;

public class PeriodTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(double minute) => Start.AddMinutes(minute);

    private static Reception Heard(string radio, double minute, string router, string content, double snr = 5) =>
        new(At(minute), radio, snr, -90, Packet.TryParse(Convert.FromHexString($"0941{router}{content}"))!);

    private static Snapshot Data(double from, double to, params Reception[] heard) =>
        new(heard, [], [], 0, [new Listening(At(from), At(to))], []);

    [Fact]
    public void MarkersSurviveRestartInOrderOfTime()
    {
        var folder = Directory.CreateTempSubdirectory("msm-test-").FullName;
        var log = new MarkerLog(folder);
        Assert.Null(log.Add(At(30), "  Moved the\tantenna ", "A", At(60)));
        Assert.Null(log.Add(At(10), "Swapped radios", null, At(60)));

        Assert.Equal([new Marker(At(10), "Swapped radios"), new Marker(At(30), "Moved the antenna", "A")], new MarkerLog(folder).All);

        Assert.Null(log.Remove(log.All[0]));
        Assert.Equal("Moved the antenna", Assert.Single(new MarkerLog(folder).All).Note);
    }

    [Fact]
    public void MarkerNeedsANoteAndATimeThatHasCome()
    {
        var log = new MarkerLog(Directory.CreateTempSubdirectory("msm-test-").FullName);
        Assert.NotNull(log.Add(At(0), "  ", null, At(60)));
        Assert.NotNull(log.Add(At(0), new string('x', MarkerLog.MaxNote + 1), null, At(60)));
        Assert.NotNull(log.Add(At(61), "Too early", null, At(60)));
        Assert.Null(log.Add(At(0), "First", null, At(60)));
        Assert.NotNull(log.Add(At(0), "Same moment", null, At(60)));
        Assert.Single(log.All);
    }

    [Fact]
    public void MarkersCutTimeIntoPeriods()
    {
        Marker[] markers = [new(At(10), "Swap"), new(At(30), "Antenna")];
        var periods = Period.Between(markers, null, At(60));

        Assert.Equal(["Since Antenna", "From Swap to Antenna", "Before Swap"], periods.Select(p => p.Label));
        Assert.Equal((At(30), At(60), true), (periods[0].From, periods[0].To, periods[0].Live));
        Assert.Equal((At(10), At(30), false), (periods[1].From, periods[1].To, periods[1].Live));
        Assert.Equal((DateTimeOffset.MinValue, At(10), false), (periods[2].From, periods[2].To, periods[2].Live));
        Assert.Equal(3, periods.Select(p => p.Key).Distinct().Count());
        Assert.DoesNotContain(periods, p => p.Preset);
    }

    [Fact]
    public void MarkerForAnotherRadioDoesNotCutThisOnesTime()
    {
        Marker[] markers = [new(At(10), "Swap"), new(At(30), "Antenna", "B")];
        Assert.Equal(["Since Swap", "Before Swap"], Period.Between(markers, "A", At(60)).Select(p => p.Label));
        Assert.Equal(3, Period.Between(markers, "B", At(60)).Count);
        Assert.Equal(3, Period.Between(markers, null, At(60)).Count);
    }

    [Fact]
    public void PresetsRunUpToNow()
    {
        var presets = Period.Presets(At(0));
        Assert.Contains(presets, p => p.Key == Period.Default);
        Assert.All(presets, p => Assert.True(p.Preset && p.Live && p.To == At(0)));
        Assert.Equal(At(0).AddHours(-4), presets[0].From);
        Assert.False(presets[^1].Rolling);
    }

    [Fact]
    public void TestPeriodCoversOneMoreIntervalAfterItsLastMessage()
    {
        var plan = new TestPlan(["A"], "#test", 2, 5);
        TestShot Shot(double minute) => new(At(minute), "A", "T1", null, null);

        var finished = Period.Of(new TestRun(1, At(0), plan, TestState.Finished, [Shot(0), Shot(5)]), At(600));
        Assert.Equal(("test:1", At(0), At(10), false), (finished.Key, finished.From, finished.To, finished.Live));

        var running = Period.Of(new TestRun(2, At(0), plan, TestState.Running, [Shot(0)]), At(3));
        Assert.Equal((At(3), true), (running.To, running.Live));

        Assert.Equal(At(7), Period.Of(new TestRun(3, At(0), plan, TestState.Finished, [Shot(0), Shot(5)]), At(7)).To);
    }

    [Fact]
    public void ViewOfAPeriodHoldsOnlyWhatWasHeardThen()
    {
        var data = Data(0, 60, Heard("A", 5, "a1b2", "01", 2), Heard("A", 20, "a1b2", "02", 8), Heard("A", 25, "c3d4", "03"), Heard("A", 50, "c3d4", "04"));
        var view = new MeshView(data, At(60)).Within(At(10), At(40));

        Assert.Equal(2, view.Data.Receptions.Count);
        Assert.Equal(TimeSpan.FromMinutes(30), view.ListeningTime(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        Assert.Equal(At(40), view.Now);
        Assert.Equal(4, view.TypicalPerHour);
        Assert.Equal(8, view.Routers.Single(r => r.Id == "a1b2").TypicalSnr);
    }

    [Fact]
    public void ComparisonStopsWhereThePeriodEnds()
    {
        var a = Data(0, 60, Heard("A", 10, "a1b2", "01"), Heard("A", 40, "a1b2", "02"));
        var b = Data(0, 60, Heard("B", 10, "a1b2", "01"), Heard("B", 50, "a1b2", "03"));
        var c = Merge.Compare([("A", a), ("B", b)], At(5), At(30));
        Assert.Equal((1, TimeSpan.FromMinutes(25)), (c.Transmissions, c.Together));
    }
}
