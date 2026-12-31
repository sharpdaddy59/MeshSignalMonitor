using System.Text.Json;

namespace MeshSignalMonitor;

public enum TestKind { Messages, Pings }

/// <summary>Messages or pings to send at regular intervals, by several radios in turn so that they face the same conditions.</summary>
/// <param name="Channel">Not used for pings.</param>
public sealed record TestPlan(IReadOnlyList<string> Radios, string Channel, int Count, int Minutes, TestKind Kind = TestKind.Messages)
{
    // Every message is repeated all over the area, so a test must leave room for everyone else.
    public const int MaxMessages = 30, MinMinutes = 2, MaxMinutes = 240;

    // A ping goes no further than the nearest repeaters, but each of those answers only 4 a 2 minutes, from anyone.
    public const int MaxPings = 60, MinPingMinutes = 1;

    public int MaxTotal => Kind == TestKind.Pings ? MaxPings : MaxMessages;
    public int MinGap => Kind == TestKind.Pings ? MinPingMinutes : MinMinutes;
    private string Things => Kind == TestKind.Pings ? "pings" : "messages";

    public int Total => Count * Radios.Count;
    public TimeSpan Duration => TimeSpan.FromMinutes((double)(Total - 1) * Minutes);

    public static bool Allows(string channel) => !channel.Trim().Equals(MeshSignalMonitor.Channel.Public.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Why the plan can't be run, or null.</summary>
    public string? Problem() => this switch
    {
        { Radios.Count: 0 } => "Choose at least one radio.",
        { Kind: TestKind.Messages, Channel.Length: 0 } => "Choose a channel.",
        { Kind: TestKind.Messages } when !Allows(Channel) => "Tests can't use the Public channel.",
        { Count: < 1 } => $"Send at least one {Things[..^1]}.",
        _ when (long)Count * Radios.Count > MaxTotal => $"A test can send at most {MaxTotal} {Things} in all.",
        _ when Minutes < MinGap || Minutes > MaxMinutes => $"Leave {MinGap} to {MaxMinutes} minutes between {Things}.",
        _ => null,
    };
}

/// <param name="Sent">The message as sent, or null if it wasn't, or if that is uncertain.</param>
/// <param name="Ping">In a ping test, the ping and its answers, or null if it wasn't sent, or if that is uncertain.</param>
public sealed record TestShot(DateTimeOffset Time, string Radio, string Label, SentMessage? Sent, string? Error, Ping? Ping = null);

public enum TestState { Running, Finished, Stopped, Interrupted }

public sealed record TestRun(int Number, DateTimeOffset Started, TestPlan Plan, TestState State, IReadOnlyList<TestShot> Shots);

/// <summary>Runs one test at a time and remembers them all. A test cut short is never resumed.</summary>
public sealed class TestRunner : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly Func<string, string, bool> _canSend;
    private readonly Func<string, string, string, Task<SentMessage>> _send;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<string, bool> _canPing;
    private readonly Func<string, Task<Ping>> _ping;
    private volatile IReadOnlyList<TestRun> _runs;
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;
    private TestState _endAs;

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<TestRun> Runs => _runs;
    public TestRun? Current => _runs is [.., { State: TestState.Running } run] ? run : null;

    /// <summary>When the next message is due. Only means something while a test runs.</summary>
    public DateTimeOffset NextAt { get; private set; }

    public TestRunner(RadioHub hub, string dataFolder)
        : this(Path.Combine(dataFolder, "tests.json"), hub.CanSend, hub.SendAsync, Task.Delay, hub.CanPing, hub.PingAsync) { }

    public TestRunner(string path, Func<string, string, bool> canSend, Func<string, string, string, Task<SentMessage>> send,
        Func<TimeSpan, CancellationToken, Task> delay, Func<string, bool>? canPing = null, Func<string, Task<Ping>>? ping = null)
    {
        (_path, _canSend, _send, _delay) = (path, canSend, send, delay);
        _canPing = canPing ?? (_ => false);
        _ping = ping ?? (_ => throw new IOException("Pings aren't available."));
        var runs = File.Exists(path) ? JsonSerializer.Deserialize<List<TestRun>>(File.ReadAllText(path)) ?? [] : [];
        _runs = runs.Select(r => r.State == TestState.Running ? r with { State = TestState.Interrupted } : r).ToList();
    }

    /// <summary>Starts sending. Returns the reason if that isn't possible.</summary>
    public string? Start(TestPlan plan)
    {
        lock (_gate)
        {
            plan = plan with { Radios = plan.Radios.Distinct().ToList() };
            if (plan.Problem() is { } problem) return problem;
            if (Current is not null || !_running.IsCompleted) return "Another test is still running.";
            if (plan.Kind == TestKind.Pings)
            {
                if (plan.Radios.FirstOrDefault(r => !_canPing(r)) is { } notReady) return $"{notReady} isn't ready.";
            }
            else if (plan.Radios.FirstOrDefault(r => !_canSend(r, plan.Channel)) is { } radio)
                return $"{radio} isn't ready, or doesn't have the channel {plan.Channel}.";

            var run = new TestRun(_runs.Count == 0 ? 1 : _runs[^1].Number + 1, DateTimeOffset.Now, plan, TestState.Running, []);
            NextAt = run.Started;
            _runs = [.. _runs, run];
            Save();
            _endAs = TestState.Finished;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _running = Task.Run(() => RunAsync(run, token), CancellationToken.None);
            return null;
        }
    }

    public void Stop() => End(TestState.Stopped);

    private void End(TestState state)
    {
        lock (_gate)
        {
            if (Current is null || _stop is not { IsCancellationRequested: false }) return;
            _endAs = state;
            _stop.Cancel();
        }
    }

    private async Task RunAsync(TestRun run, CancellationToken stop)
    {
        var (number, plan) = (run.Number, run.Plan);
        for (var i = 0; i < plan.Total && !stop.IsCancellationRequested; i++)
        {
            var turn = i % plan.Radios.Count;
            var radio = plan.Radios[turn];
            var label = $"T{number} {(char)('A' + turn)}{i / plan.Radios.Count + 1}/{plan.Count}";
            var time = DateTimeOffset.Now;
            TestShot shot;
            try
            {
                shot = plan.Kind == TestKind.Pings
                    ? new TestShot(time, radio, label, null, null, await _ping(radio))
                    : new TestShot(time, radio, label, await _send(radio, plan.Channel, label), null);
            }
            catch (Exception e) { shot = new TestShot(time, radio, label, null, e.Message); }

            // Counted from this message, so that nothing is sent in a burst after the PC has been asleep.
            NextAt = time.AddMinutes(plan.Minutes);
            Update(run = run with { Shots = [.. run.Shots, shot] });
            if (i == plan.Total - 1) break;
            var wait = NextAt - DateTimeOffset.Now;
            try { await _delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, stop); }
            catch (OperationCanceledException) { break; }
        }
        lock (_gate) Update(run with { State = run.Shots.Count == plan.Total ? TestState.Finished : _endAs });
    }

    private void Update(TestRun run)
    {
        lock (_gate)
        {
            _runs = [.. _runs.SkipLast(1), run];
            Save();
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_runs, Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not save the tests: {e.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        End(TestState.Interrupted);
        await _running;
    }
}

public enum ShotOutcome { NotCounted, Waiting, PickedUp, NoRepeats }

/// <param name="Hops">The most repeaters any copy we heard had been through.</param>
public sealed record ShotResult(TestShot Shot, ShotOutcome Outcome, IReadOnlyList<string> FirstRouters, int Hops);

/// <param name="Counted">Messages certainly sent, long enough ago to judge.</param>
/// <param name="WentFurther">Passed on by at least one more repeater after the first.</param>
/// <param name="FirstRouters">Who took messages straight from the radio, and how many.</param>
public sealed record RadioResult(
    string Radio, string IdSizes, int Counted, int NotCounted, int PickedUp, int WentFurther, IReadOnlyList<(string Id, int Count)> FirstRouters);

/// <summary>What became of a test's messages, worked out from everything heard so far.</summary>
public sealed record TestResult(IReadOnlyList<ShotResult> Shots, IReadOnlyList<RadioResult> Radios)
{
    public static readonly TimeSpan RepeatWait = TimeSpan.FromSeconds(30);

    public static TestResult Of(TestRun run, IReadOnlyDictionary<GroupText, Exchange> messages, Func<string, string> resolve, DateTimeOffset now)
    {
        var shots = run.Shots.Select(shot =>
        {
            if (shot.Sent is null) return new ShotResult(shot, ShotOutcome.NotCounted, [], 0);
            var message = messages.GetValueOrDefault(shot.Sent.Text);
            var first = message?.FirstRouters.Select(resolve).Distinct().ToList() ?? [];
            return new ShotResult(shot,
                first.Count > 0 ? ShotOutcome.PickedUp : now - shot.Time < RepeatWait ? ShotOutcome.Waiting : ShotOutcome.NoRepeats,
                first, message?.Copies.Where(c => c.Packet.IsFlood).Select(c => c.Packet.Hops).DefaultIfEmpty().Max() ?? 0);
        }).ToList();

        return new TestResult(shots, run.Plan.Radios.Select(radio =>
        {
            var mine = shots.Where(s => s.Shot.Radio == radio).ToList();
            var counted = mine.Where(s => s.Outcome is ShotOutcome.PickedUp or ShotOutcome.NoRepeats).ToList();
            return new RadioResult(radio,
                string.Join(" and ", mine.Select(s => s.Shot.Sent?.IdBytes).OfType<int>().Distinct().Order().Select(n => $"{n}-byte")),
                counted.Count, mine.Count(s => s.Outcome == ShotOutcome.NotCounted),
                counted.Count(s => s.Outcome == ShotOutcome.PickedUp), counted.Count(s => s.Hops > 1),
                counted.SelectMany(s => s.FirstRouters).GroupBy(id => id).Select(g => (g.Key, g.Count()))
                    .OrderByDescending(g => g.Item2).ThenBy(g => g.Key, StringComparer.Ordinal).ToList());
        }).ToList());
    }
}
