using System.Text.Json;

namespace MeshSignalMonitor;

/// <param name="Folder">Where its files are, relative to the data folder.</param>
/// <param name="Connect">Whether the dashboard connects to it on starting.</param>
public sealed record KnownRadio(string Name, string Folder, bool Connect);

/// <summary>Remembers the radios in use. Each has its own files, since each hears a different mesh.</summary>
public sealed class RadioStore
{
    public const string FirstRadio = "KBBM7257"; // its files sit in the data folder itself, from before there were others

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private List<KnownRadio> _radios;

    public string DataFolder { get; }
    public IReadOnlyList<KnownRadio> Radios => _radios;

    public RadioStore(string dataFolder)
    {
        DataFolder = dataFolder;
        Directory.CreateDirectory(dataFolder);
        _path = Path.Combine(dataFolder, "radios.json");
        _radios = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<KnownRadio>>(File.ReadAllText(_path)) ?? []
            : [new KnownRadio(FirstRadio, ".", true)];
    }

    public string FolderOf(KnownRadio radio) => Path.GetFullPath(Path.Combine(DataFolder, radio.Folder));

    public KnownRadio GetOrAdd(string name)
    {
        name = RadioScanner.ShortName(name.Trim());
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
        _radios = _radios.Select(r => r.Name == name ? r with { Connect = connect } : r).ToList();
        Save();
    }

    private void Save()
    {
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_radios, Json));
        File.Move(_path + ".tmp", _path, overwrite: true);
    }
}
