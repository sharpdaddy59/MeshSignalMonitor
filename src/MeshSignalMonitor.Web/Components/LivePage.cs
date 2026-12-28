using Microsoft.AspNetCore.Components;

namespace MeshSignalMonitor.Web.Components;

/// <summary>A page that redraws whenever the feed has news.</summary>
public abstract class LivePage : ComponentBase, IDisposable
{
    [Inject] protected Feed Feed { get; set; } = null!;
    [Inject] protected Selection Selection { get; set; } = null!;
    [Inject] protected MarkerLog Markers { get; set; } = null!;
    [Inject] protected TestRunner Runner { get; set; } = null!;

    /// <summary>Radios worth showing: in use, or with something recorded.</summary>
    protected IReadOnlyList<RadioPicture> Available =>
        Feed.Picture.Radios.Where(r => r.Wanted || r.View.Data.Receptions.Count > 0).ToList();

    /// <summary>The chosen radio, or all of them.</summary>
    protected IReadOnlyList<RadioPicture> Radios =>
        Available.Where(r => r.Name == Selection.Radio).ToList() is { Count: 1 } one ? one : Available;

    protected MeshView View => Radios is [var only] ? only.View : Feed.Picture.All;

    /// <summary>The period this tab is looking at, always with a start and some length.</summary>
    protected Period Scope
    {
        get
        {
            var all = Feed.Picture.All;
            var presets = Period.Presets(all.Now);
            var period = presets.Concat(Period.Between(Markers.All, Selection.Radio, all.Now)).Concat(Period.During(Runner.Runs, all.Now))
                .FirstOrDefault(p => p.Key == Selection.Period) ?? presets.First(p => p.Key == Period.Default);
            if (period.From == DateTimeOffset.MinValue)
            {
                var first = all.Data.Receptions.Select(r => r.Time).Take(1).Concat(all.Data.Listening.Select(l => l.Start).Take(1))
                    .DefaultIfEmpty(period.To.AddDays(-1)).Min();
                period = period with { From = first < period.To ? first : period.To.AddDays(-1) };
            }
            return period.To - period.From < TimeSpan.FromMinutes(1) ? period with { To = period.From.AddMinutes(1) } : period;
        }
    }

    /// <summary>Where a chart of the period starts and ends. A fixed length of time ends on a round time, so its slots are round too.</summary>
    protected static (DateTimeOffset From, DateTimeOffset To) Span(Period period, int slots)
    {
        if (!period.Rolling) return (period.From, period.To);
        var range = period.To - period.From;
        var to = Format.RoundUp(period.To, range / slots);
        return (to - range, to);
    }

    // Worked out once for each picture and period, however often the page is drawn.
    private (Picture? Picture, Period? Period) _madeFor;
    private readonly Dictionary<object, object?> _made = [];

    protected T Once<T>(Period scope, object key, Func<T> make)
    {
        if (!ReferenceEquals(_madeFor.Picture, Feed.Picture) || _madeFor.Period != scope)
        {
            _made.Clear();
            _madeFor = (Feed.Picture, scope);
        }
        if (!_made.TryGetValue(key, out var made)) _made[key] = made = make();
        return (T)made!;
    }

    /// <summary>What a radio, or all of them, heard within the period.</summary>
    protected MeshView In(MeshView full, Period scope) => Once(scope, full, () => full.Within(scope.From, scope.To));

    protected override void OnInitialized() => Feed.Updated += Refresh;
    private void Refresh() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Feed.Updated -= Refresh;
        GC.SuppressFinalize(this);
    }
}
