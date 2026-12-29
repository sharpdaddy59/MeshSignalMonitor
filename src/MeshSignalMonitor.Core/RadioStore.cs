using System.Text.Json;

namespace MeshSignalMonitor;

/// <param name="Folder">Where its files are, relative to the data folder.</param>
/// <param name="Connect">Whether the dashboard connects to it on starting.</param>
/// <param name="Position">Where it is, if known: typed in by the user, or as the radio itself tells.</param>
public sealed record KnownRadio(string Name, string Folder, bool Connect, Position? Position = null);

/// <summary>Remembers the radios in use. Each has its own files, since each hears a different mesh.</summary>
public sealed class RadioStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _gate = new();
    private volatile List<KnownRadio> _radios;

    public string DataFolder { get; }
    public IReadOnlyList<KnownRadio> Radios => _radios;

    public RadioStore(string dataFolder)
    {
        DataFolder = dataFolder;
        Directory.CreateDirectory(dataFolder);
        _path = Path.Combine(dataFolder, "radios.json");
        _radios = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<KnownRadio>>(File.ReadAllText(_path)) ?? []
            : [];
    }

    public string FolderOf(KnownRadio radio) => Path.GetFullPath(Path.Combine(DataFolder, radio.Folder));

    public KnownRadio GetOrAdd(string name)
    {
        name = RadioScanner.ShortName(name.Trim());
        using var _ = _gate.EnterScope();
        if (_radios.Find(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known) return known;

        // The name comes from the radio, so only harmless characters make it into a path.
        var safe = string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var folder = $"radios/{safe}";
        for (var n = 2; _radios.Exists(r => r.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)); n++) folder = $"radios/{safe}-{n}";
        var added = new KnownRadio(name, folder, false);
        _radios = [.. _radios, added];
        Save();
        return added;
    }

    public void SetConnect(string name, bool connect)
    {
        using var _ = _gate.EnterScope();
        _radios = _radios.Select(r => r.Name == name ? r with { Connect = connect } : r).ToList();
        Save();
    }

    /// <param name="position">Null to forget it.</param>
    /// <param name="onlyIfUnknown">For what the radio itself tells, which must not replace what the user typed in.</param>
    public void SetPosition(string name, Position? position, bool onlyIfUnknown = false)
    {
        using var _ = _gate.EnterScope();
        if (_radios.Find(r => r.Name == name) is not { } radio || radio.Position == position) return;
        if (onlyIfUnknown && radio.Position is not null) return;
        _radios = _radios.Select(r => r.Name == name ? r with { Position = position } : r).ToList();
        Save();
    }

    private void Save()
    {
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_radios, Json));
        File.Move(_path + ".tmp", _path, overwrite: true);
    }
}
