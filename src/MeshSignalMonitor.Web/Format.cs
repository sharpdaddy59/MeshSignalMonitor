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

    public static string Db(double value) => value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture).Replace('-', '\u2212');

    /// <summary>A CSS percentage.</summary>
    public static string Pct(double fraction) => (fraction * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";

    public static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Clock(DateTimeOffset t, TimeSpan range) => t.ToString(range.TotalDays > 1.5 ? "ddd HH:mm" : "HH:mm", CultureInfo.CurrentCulture);

    private static readonly TimeSpan[] TickSteps =
        [.. new[] { 0.25, 0.5, 1, 2, 3, 6, 12, 24, 48, 168 }.Select(TimeSpan.FromHours)];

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
