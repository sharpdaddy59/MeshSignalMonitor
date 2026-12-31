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
    private readonly List<Reception> _receptions = [];
    private readonly List<Listening> _listening = [];
    private readonly string _radio, _listeningPath, _sentPath, _channelsPath, _pingsPath;
    private readonly MessageLog _messages = new();
    private readonly Dictionary<int, Channel> _channels = new() { [-1] = Channel.Public };
    private readonly string? _messagesPath;
    private readonly List<SentMessage> _sent = [];
    private readonly List<Ping> _pings = [];
    private bool _channelsLoaded, _replaying = true;

    public string SummaryPath { get; }
    public int Packets { get; private set; }

    /// <summary>Put before every console line, to tell several radios apart.</summary>
    public string ConsolePrefix { get; init; } = "";

    internal void Say(string line) => Console.WriteLine(ConsolePrefix + line);

    /// <summary>Changes whenever there is something new to show.</summary>
    public int Version { get; private set; }

    public Recorder(string folder, string radio = "", bool messages = true)
    {
        _radio = radio;
        Directory.CreateDirectory(folder);
        var logPath = Path.Combine(folder, "packets.csv");
        _nodesPath = Path.Combine(folder, "nodes.tsv");
        _listeningPath = Path.Combine(folder, "listening.csv");
        _sentPath = Path.Combine(folder, "sent.tsv");
        _channelsPath = Path.Combine(folder, "channels.txt");
        _pingsPath = Path.Combine(folder, "pings.csv");
        SummaryPath = Path.Combine(folder, "routers.csv");
        if (messages) _messagesPath = Path.Combine(folder, "messages.csv");

        if (File.Exists(_nodesPath))
            foreach (var parts in File.ReadLines(_nodesPath).Select(l => l.Split('\t')))
                if (parts.Length >= 3 && Enum.TryParse<NodeType>(parts[1], out var type))
                    _nodes[parts[0]] = new Node(parts[0], type, parts[2], ReadPosition(parts));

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
        LoadChannels();
        LoadSent();
        if (File.Exists(_pingsPath)) _pings.AddRange(Ping.FromCsv(File.ReadLines(_pingsPath), radio));
        LoadListening();
        var isNew = !File.Exists(logPath);
        _log = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        if (isNew) _log.WriteLine("time,snr_db,rssi_dbm,raw_hex");
        else if (_log.BaseStream.Length > 0) _log.WriteLine(); // in case the last run was cut off mid-line
    }

    /// <summary>
    /// Hashtag channels seen on the radio before, so their messages can be read while it is not connected.
    /// They get slots below zero, which keeps them out of the channels that can be sent to.
    /// </summary>
    private void LoadChannels()
    {
        if (!File.Exists(_channelsPath)) return;
        foreach (var channel in File.ReadLines(_channelsPath).Select(Channel.FromHashtag).OfType<Channel>())
            _channels[-2 - _channels.Count] = channel;
    }

    private void LoadSent()
    {
        if (!File.Exists(_sentPath)) return;
        foreach (var parts in File.ReadLines(_sentPath).Select(l => l.Split('\t', 6)))
            if (parts.Length == 6
                && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, out var time)
                && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var stamp) && stamp is >= 0 and <= uint.MaxValue)
                _sent.Add(new SentMessage(time, _radio,
                    new GroupText(parts[3], DateTimeOffset.FromUnixTimeSeconds(stamp).ToLocalTime(), parts[4], parts[5]),
                    int.TryParse(parts[2], CultureInfo.InvariantCulture, out var bytes) ? bytes : null));
    }

    /// <summary>Keeps a message the radio agreed to send. Unlike heard ones, these can't be rebuilt from packets.csv.</summary>
    public void RecordSent(SentMessage message)
    {
        lock (_gate)
        {
            _sent.Add(message);
            Version++;
            var (channel, stamp, sender, text) = message.Text;
            Say($"{message.Time:HH:mm:ss}  [{channel}] sent: {text}");
            try
            {
                File.AppendAllText(_sentPath, string.Create(CultureInfo.InvariantCulture,
                    $"{message.Time:O}\t{stamp.ToUnixTimeSeconds()}\t{message.IdBytes}\t{channel}\t{Clean(sender)}\t{text}\n"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Say($"The message was sent, but could not be saved: {e.Message}");
            }
        }
    }

    /// <summary>Keeps a ping and its answers.</summary>
    public void RecordPing(Ping ping)
    {
        lock (_gate)
        {
            _pings.Add(ping);
            Version++;
            Say($"{ping.Time:HH:mm:ss}  ping: {(ping.Replies.Count == 1 ? "1 repeater" : $"{ping.Replies.Count} repeaters")} answered");
            try
            {
                File.AppendAllText(_pingsPath, (File.Exists(_pingsPath) ? "" : Ping.CsvHeader + "\n") + ping.ToCsv());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Say($"The ping was sent, but could not be saved: {e.Message}");
            }
        }
    }

    /// <summary>The radio's own slot for a channel, or null if it doesn't have that channel.</summary>
    public byte? SlotOf(string channel)
    {
        lock (_gate) return SendableUnlocked().Where(c => c.Name == channel).Select(c => (byte?)c.Slot).FirstOrDefault();
    }

    // Named as in the message list, where a key that is known by two names goes by the first.
    private IEnumerable<(string Name, byte Slot)> SendableUnlocked() => _channels.Where(c => c.Key >= 0).OrderBy(c => c.Key)
        .Select(c => (ChannelList().First(k => k.Key.AsSpan().SequenceEqual(c.Value.Key)).Name, (byte)c.Key));

    /// <summary>Channels the radio can send to.</summary>
    public IReadOnlyList<string> Sendable()
    {
        lock (_gate) return SendableUnlocked().Select(c => c.Name).Distinct().ToList();
    }

    private void LoadListening()
    {
        if (File.Exists(_listeningPath))
            foreach (var parts in File.ReadLines(_listeningPath).Select(l => l.Split(',')))
                if (parts.Length == 2
                    && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, out var start)
                    && DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, out var end))
                    _listening.Add(new Listening(start, end));

        // Packets prove we were listening. This also covers logs from before listening times were kept.
        var known = _listening.ToList();
        var extra = new List<Listening>();
        foreach (var time in _receptions.Select(r => r.Time).Where(t => !known.Any(l => l.Start <= t && t <= l.End)))
            Extend(extra, time, TimeSpan.FromMinutes(15));
        _listening.AddRange(extra);
        _listening.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    private static void Extend(List<Listening> periods, DateTimeOffset time, TimeSpan maxGap)
    {
        if (periods.Count > 0 && time - periods[^1].End <= maxGap)
        {
            if (time > periods[^1].End) periods[^1] = periods[^1] with { End = time };
        }
        else periods.Add(new Listening(time, time));
    }

    /// <summary>Notes that the radio is connected and answering, so silence can be told from absence.</summary>
    public void MarkListening(DateTimeOffset time)
    {
        lock (_gate)
        {
            Extend(_listening, time, TimeSpan.FromSeconds(90));
            Version++;
        }
    }

    public Snapshot Snapshot()
    {
        lock (_gate)
        {
            var messages = _messages.Read(ChannelList());
            return new Snapshot(_receptions.ToArray(), _nodes.Values.ToArray(), messages,
                _messages.Count - messages.Count, _listening.ToArray(),
                _channels.OrderBy(c => c.Key < -1).ThenBy(c => c.Key).Select(c => c.Value.Name).Distinct().ToList()) { Sent = _sent.ToArray(), Pings = _pings.ToArray() };
        }
    }

    private List<Channel> ChannelList() => _channels.Values.DistinctBy(c => Convert.ToHexString(c.Key)).ToList();

    public void Record(DateTimeOffset time, double snr, int rssi, byte[] raw)
    {
        lock (_gate)
        {
            _log.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{time:O},{snr},{rssi},{Convert.ToHexStringLower(raw)}"));
            if (Apply(time, snr, rssi, raw) is { } id)
                Say(string.Create(CultureInfo.InvariantCulture,
                    $"{time:HH:mm:ss}  {id,-6}  SNR {snr,6:0.00}  RSSI {rssi,4}  {Summary.NameFor(id, _nodes.Values)}"));
        }
    }

    public void Learn(Node node)
    {
        lock (_gate) LearnUnlocked(node, heard: false);
    }

    /// <summary>A channel slot read from the radio; an unused slot has no name.</summary>
    public void SetChannel(int index, string name, byte[] key)
    {
        lock (_gate)
        {
            if (name.Length == 0)
            {
                _channels.Remove(index);
                return;
            }
            _channels[index] = new Channel(Clean(name), key);
            _messages.Retry();
            Version++;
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
            // Only names are kept, and only where the name gives the key. Other keys stay in memory.
            var hashtags = _channels.Values
                .Where(c => Channel.FromHashtag(c.Name) is { } h && h.Key.AsSpan().SequenceEqual(c.Key))
                .Select(c => c.Name).Distinct().Order(StringComparer.Ordinal).ToList();
            if (hashtags.Count > 0) Replace(_channelsPath, string.Concat(hashtags.Select(n => n + "\n")), bom: false);
            Say($"Channels: {string.Join(", ", _channels.Values.Select(c => c.Name).Distinct())}");
        }
        Save();
    }

    /// <summary>Text from strangers must not carry line breaks or terminal escape codes.</summary>
    private static string Clean(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    private static Position? ReadPosition(string[] parts) =>
        parts.Length >= 5
        && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude)
        && double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude)
            ? new Position(latitude, longitude)
            : null;

    private static string Line(Node node) => node.Position is { } p
        ? string.Create(CultureInfo.InvariantCulture, $"{node.PublicKey}\t{node.Type}\t{node.Name}\t{p.Latitude:0.######}\t{p.Longitude:0.######}\n")
        : $"{node.PublicKey}\t{node.Type}\t{node.Name}\n";

    /// <param name="heard">
    /// True for an advert just heard, whose position is the newest there is. The radio's contact list can be
    /// older, so its position only fills a gap. A node that sends no position keeps the one known before.
    /// </param>
    private void LearnUnlocked(Node node, bool heard)
    {
        node = node with { Name = Clean(node.Name) };
        _nodes.TryGetValue(node.PublicKey, out var old);
        if (old?.Position is not null && (node.Position is null || !heard)) node = node with { Position = old.Position };
        if (node.Name.Length == 0 || old == node) return;
        _nodes[node.PublicKey] = node;
        _nodesChanged = true;
        Version++;
    }

    private string? Apply(DateTimeOffset time, double snr, int rssi, byte[] raw)
    {
        Packets++;
        Version++;
        if (Packet.TryParse(raw) is not { } packet) return null;
        var reception = new Reception(time, _radio, snr, rssi, packet);
        _receptions.Add(reception);
        if (packet.TryReadAdvert() is { } node) LearnUnlocked(node, heard: true);
        if (_messagesPath is not null && _messages.Add(reception) && !_replaying
            && GroupText.TryDecrypt(packet, _channels.Values) is { } message)
            Say($"{time:HH:mm:ss}  [{message.Channel}] {Clean(message.Sender)}: {Clean(message.Text)}");
        if (reception.RouterId is not { } id) return null;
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
                Replace(_nodesPath, string.Concat(_nodes.Values.Select(Line)), bom: false);
                _nodesChanged = false;
            }
            Replace(_listeningPath, string.Concat(_listening.Select(l => $"{l.Start:O},{l.End:O}\n")), bom: false);
            Replace(SummaryPath, Summary.ToCsv(_stats, _nodes.Values), bom: true); // BOM so Excel reads emoji names
            if (_messagesPath is not null && _channelsLoaded)
                Replace(_messagesPath, _messages.ToCsv(ChannelList()), bom: true);
            Say($"[{DateTime.Now:HH:mm:ss}] {Packets} packets logged, {_stats.Count} routers heard. Summary updated.");
        }
    }

    private void Replace(string path, string content, bool bom)
    {
        try
        {
            File.WriteAllText(path + ".tmp", content, new UTF8Encoding(bom));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not update {Path.GetFileName(path)} (open in Excel?). Will retry. {e.Message}");
        }
    }

    public void Dispose() => _log.Dispose();
}
