using System.Globalization;
using System.Text;

namespace MeshSignalMonitor;

public sealed class RouterStats
{
    public int Count { get; private set; }
    public double SnrSum { get; private set; }
    public double SnrMin { get; private set; } = double.MaxValue;
    public double SnrMax { get; private set; } = double.MinValue;
    public long RssiSum { get; private set; }
    public int RssiMin { get; private set; } = int.MaxValue;
    public int RssiMax { get; private set; } = int.MinValue;
    public DateTimeOffset FirstHeard { get; private set; }
    public DateTimeOffset LastHeard { get; private set; }

    public void Add(DateTimeOffset time, double snr, int rssi)
    {
        if (Count++ == 0) FirstHeard = time;
        LastHeard = time;
        SnrSum += snr;
        SnrMin = Math.Min(SnrMin, snr);
        SnrMax = Math.Max(SnrMax, snr);
        RssiSum += rssi;
        RssiMin = Math.Min(RssiMin, rssi);
        RssiMax = Math.Max(RssiMax, rssi);
    }
}

public static class Summary
{
    public const string Header =
        "router_id,router_name,count,avg_snr_db,min_snr_db,max_snr_db," +
        "avg_rssi_dbm,min_rssi_dbm,max_rssi_dbm,first_heard,last_heard";

    public static string NameFor(string id, IEnumerable<Node> nodes)
    {
        var names = nodes
            .Where(n => n.Type is NodeType.Repeater or NodeType.Room && n.PublicKey.StartsWith(id, StringComparison.Ordinal))
            .Select(n => n.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
        return names.Count switch
        {
            0 => "unknown",
            1 => names[0],
            _ => "ambiguous: " + string.Join(" | ", names),
        };
    }

    public static string ToCsv(IReadOnlyDictionary<string, RouterStats> stats, IReadOnlyCollection<Node> nodes)
    {
        var inv = CultureInfo.InvariantCulture;
        var csv = new StringBuilder().AppendLine(Header);
        foreach (var (id, s) in stats.OrderByDescending(p => p.Value.Count).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            csv.AppendLine(string.Join(',',
                Field(id), Field(NameFor(id, nodes)), s.Count.ToString(inv),
                (s.SnrSum / s.Count).ToString("0.00", inv), s.SnrMin.ToString("0.00", inv), s.SnrMax.ToString("0.00", inv),
                ((double)s.RssiSum / s.Count).ToString("0.0", inv), s.RssiMin.ToString(inv), s.RssiMax.ToString(inv),
                s.FirstHeard.ToString("yyyy-MM-dd HH:mm:ss", inv), s.LastHeard.ToString("yyyy-MM-dd HH:mm:ss", inv)));
        }
        return csv.ToString();
    }

    /// <summary>Quotes a text field. Names arrive over the radio, so formulas are defused for spreadsheets.</summary>
    public static string Field(string value)
    {
        value = value.ReplaceLineEndings(" ");
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
