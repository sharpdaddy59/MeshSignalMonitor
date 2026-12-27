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

    /// <summary>A round axis step giving at most about four gridlines.</summary>
    public static int Step(double max)
    {
        for (var unit = 1; ; unit *= 10)
            foreach (var step in new[] { unit, 2 * unit, 5 * unit })
                if (max / step <= 4) return step;
    }
}
