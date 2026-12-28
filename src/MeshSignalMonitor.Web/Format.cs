using System.Globalization;

namespace MeshSignalMonitor.Web;

public static class Format
{
    public static string Ago(TimeSpan t) => t.TotalSeconds < 5 ? "just now" : Span(t) + " ago";

    public static string Span(TimeSpan t) => t switch
    {
        { TotalSeconds: < 60 } => $"{t.TotalSeconds:0} s",
        { TotalMinutes: < 60 } => $"{Math.Floor(t.TotalMinutes)} min",
        { TotalHours: < 48 } => $"{Math.Floor(t.TotalHours)} h",
        _ => $"{Math.Floor(t.TotalDays)} days",
    };

    /// <summary>A length of time to the minute, where <see cref="Span"/> would round it down to whole hours.</summary>
    public static string Length(TimeSpan t) => t.TotalHours is >= 1 and < 48 ? $"{Math.Floor(t.TotalHours)} h {t.Minutes} min" : Span(t);

    public static string Db(double value) => value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture).Replace('-', '\u2212');

    /// <summary>A CSS percentage.</summary>
    public static string Pct(double fraction) => (fraction * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";

    public static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Clock(DateTimeOffset t, TimeSpan range) => t.ToString(range.TotalDays > 1.5 ? "ddd HH:mm" : "HH:mm", CultureInfo.CurrentCulture);

    /// <summary>A period in a few words, to follow a count: "last 24 hours", "in total", "this period".</summary>
    public static string Short(Period period) =>
        period.Rolling ? char.ToLowerInvariant(period.Label[0]) + period.Label[1..] : period.Key == "all" ? "in total" : "this period";

    /// <summary>When a period started and ended, naming the day again only where it differs.</summary>
    public static string When(Period period)
    {
        var from = period.From.ToString("ddd d MMM HH:mm", CultureInfo.CurrentCulture);
        var to = period.Live ? "now" : period.To.ToString(period.To.Date == period.From.Date ? "HH:mm" : "ddd d MMM HH:mm", CultureInfo.CurrentCulture);
        return period.From == DateTimeOffset.MinValue ? $"until {to}" : $"{from} to {to}";
    }

    private static readonly TimeSpan[] TickSteps =
        [.. new[] { 1, 5, 15, 30, 60, 120, 180, 360, 720, 1440, 2880, 10080 }.Select(m => TimeSpan.FromMinutes(m))];

    /// <summary>Round clock times within a period, as axis labels: how far along each one is, and its text.</summary>
    public static IReadOnlyList<(double At, string Label)> Ticks(DateTimeOffset from, DateTimeOffset to)
    {
        var range = to - from;
        var step = TickSteps.FirstOrDefault(s => range / s <= 7, TickSteps[^1]);
        var format = step.TotalDays >= 1 ? "ddd d" : range.TotalDays > 1.5 ? "ddd HH:mm" : "HH:mm";
        var ticks = new List<(double, string)>();
        for (var t = RoundUp(from, step); t <= to; t += step)
            ticks.Add(((t - from) / range, t.ToString(format, CultureInfo.CurrentCulture)));
        return ticks;
    }

    /// <summary>The next multiple of the step, counted from midnight. Left alone if such steps don't fit a day.</summary>
    public static DateTimeOffset RoundUp(DateTimeOffset time, TimeSpan step)
    {
        var midnight = new DateTimeOffset(time.Date, time.Offset);
        if (step.TotalDays > 1) return time == midnight ? time : midnight.AddDays(1);
        if (TimeSpan.TicksPerDay % step.Ticks != 0) return time;
        return midnight + step * Math.Ceiling((time - midnight) / step);
    }

    /// <summary>A round axis step giving at most about four gridlines.</summary>
    public static int Step(double max)
    {
        for (var unit = 1; ; unit *= 10)
            foreach (var step in new[] { unit, 2 * unit, 5 * unit })
                if (max / step <= 4) return step;
    }
}
