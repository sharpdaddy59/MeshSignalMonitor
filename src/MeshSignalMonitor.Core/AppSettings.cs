using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeshSignalMonitor;

/// <summary>What the close button of the window does.</summary>
public enum OnClose { Ask, KeepRecording, Exit }

/// <summary>Where the window was, in screen pixels.</summary>
public sealed record WindowPlace(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>The choices the app remembers between runs, kept in the data folder.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private Values _values;

    private sealed record Values(OnClose OnClose = OnClose.Ask, WindowPlace? Window = null);

    public AppSettings(string dataFolder)
    {
        _path = Path.Combine(dataFolder, "app.json");
        try { _values = File.Exists(_path) ? JsonSerializer.Deserialize<Values>(File.ReadAllText(_path), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { _values = new(); }
        if (!Enum.IsDefined(_values.OnClose)) _values = _values with { OnClose = OnClose.Ask };
    }

    public OnClose OnClose { get => _values.OnClose; set => Save(_values with { OnClose = value }); }

    public WindowPlace? Window { get => _values.Window; set => Save(_values with { Window = value }); }

    private void Save(Values values)
    {
        if (values == _values) return;
        _values = values;
        try
        {
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(values, Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not save the settings: {e.Message}");
        }
    }
}
