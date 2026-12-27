using System.Globalization;
using System.Text;

namespace MeshSignalMonitor;

/// <summary>Owns the data folder: the raw packet log, the known nodes and the summary CSV.</summary>
public sealed class Recorder : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, RouterStats> _stats = [];
    private readonly Dictionary<string, Node> _nodes = [];
    private readonly StreamWriter _log;
    private readonly string _nodesPath;
    private bool _nodesChanged;
    private readonly MessageLog _messages = new();
    private readonly Dictionary<int, Channel> _channels = new() { [-1] = Channel.Public };
    private readonly string? _messagesPath;
    private bool _channelsLoaded, _replaying = true;

    public string SummaryPath { get; }
    public int Packets { get; private set; }

    public Recorder(string folder, bool messages = true)
    {
        Directory.CreateDirectory(folder);
        var logPath = Path.Combine(folder, "packets.csv");
        _nodesPath = Path.Combine(folder, "nodes.tsv");
        SummaryPath = Path.Combine(folder, "routers.csv");
        if (messages) _messagesPath = Path.Combine(folder, "messages.csv");

        if (File.Exists(_nodesPath))
            foreach (var parts in File.ReadLines(_nodesPath).Select(l => l.Split('\t', 3)))
                if (parts.Length == 3 && Enum.TryParse<NodeType>(parts[1], out var type))
                    _nodes[parts[0]] = new Node(parts[0], type, parts[2]);

        // Replaying the log makes the summary cover every run, not just this one.
        if (File.Exists(logPath))
            foreach (var parts in File.ReadLines(logPath).Select(l => l.Split(',')))
                if (parts.Length == 4
                    && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, out var time)
                    && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var snr)
                    && int.TryParse(parts[2], CultureInfo.InvariantCulture, out var rssi)
                    && parts[3].Length % 2 == 0 && parts[3].All(char.IsAsciiHexDigit))
                    Apply(time, snr, rssi, Convert.FromHexString(parts[3]));

        _replaying = false;
        var isNew = !File.Exists(logPath);
        _log = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        if (isNew) _log.WriteLine("time,snr_db,rssi_dbm,raw_hex");
        else if (_log.BaseStream.Length > 0) _log.WriteLine(); // in case the last run was cut off mid-line
    }

    public void Record(DateTimeOffset time, double snr, int rssi, byte[] raw)
    {
        lock (_gate)
        {
            _log.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{time:O},{snr},{rssi},{Convert.ToHexStringLower(raw)}"));
            if (Apply(time, snr, rssi, raw) is { } id)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{time:HH:mm:ss}  {id,-6}  SNR {snr,6:0.00}  RSSI {rssi,4}  {Summary.NameFor(id, _nodes.Values)}"));
        }
    }

    public void Learn(Node node)
    {
        lock (_gate) LearnUnlocked(node);
    }

    /// <summary>A channel slot read from the radio; an unused slot has no name.</summary>
    public void SetChannel(int index, string name, byte[] key)
    {
        lock (_gate)
        {
            if (name.Length == 0) _channels.Remove(index);
            else _channels[index] = new Channel(Clean(name), key);
        }
    }

    /// <summary>
    /// messages.csv is rebuilt from scratch, so it is left alone until the radio's channels are known.
    /// </summary>
    public void ChannelsLoaded()
    {
        lock (_gate)
        {
            _channelsLoaded = true;
            Console.WriteLine($"Channels: {string.Join(", ", _channels.Values.Select(c => c.Name).Distinct())}");
        }
        Save();
    }

    /// <summary>Text from strangers must not carry line breaks or terminal escape codes.</summary>
    private static string Clean(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    private void LearnUnlocked(Node node)
    {
        node = node with { Name = Clean(node.Name) };
        if (node.Name.Length == 0 || (_nodes.TryGetValue(node.PublicKey, out var old) && old == node)) return;
        _nodes[node.PublicKey] = node;
        _nodesChanged = true;
    }

    private string? Apply(DateTimeOffset time, double snr, int rssi, byte[] raw)
    {
        Packets++;
        if (Packet.TryParse(raw) is not { } packet) return null;
        if (packet.TryReadAdvert() is { } node) LearnUnlocked(node);
        if (_messagesPath is not null && _messages.Add(time, snr, packet) && !_replaying
            && GroupText.TryDecrypt(packet, _channels.Values) is { } message)
            Console.WriteLine($"{time:HH:mm:ss}  [{message.Channel}] {Clean(message.Sender)}: {Clean(message.Text)}");
        if (packet.Transmitter() is not { } id) return null;
        if (!_stats.TryGetValue(id, out var stats)) _stats[id] = stats = new RouterStats();
        stats.Add(time, snr, rssi);
        return id;
    }

    public void Save()
    {
        lock (_gate)
        {
            if (_nodesChanged)
            {
                Replace(_nodesPath, string.Concat(_nodes.Values.Select(n => $"{n.PublicKey}\t{n.Type}\t{n.Name}\n")), bom: false);
                _nodesChanged = false;
            }
            Replace(SummaryPath, Summary.ToCsv(_stats, _nodes.Values), bom: true); // BOM so Excel reads emoji names
            if (_messagesPath is not null && _channelsLoaded)
                Replace(_messagesPath, _messages.ToCsv(_channels.Values.DistinctBy(c => Convert.ToHexString(c.Key)).ToList()), bom: true);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {Packets} packets logged, {_stats.Count} routers heard. Summary updated.");
        }
    }

    private static void Replace(string path, string content, bool bom)
    {
        try
        {
            File.WriteAllText(path + ".tmp", content, new UTF8Encoding(bom));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not update {Path.GetFileName(path)} (open in Excel?). Will retry. {e.Message}");
        }
    }

    public void Dispose() => _log.Dispose();
}
