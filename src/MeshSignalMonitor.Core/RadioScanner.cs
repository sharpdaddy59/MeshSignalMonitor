using System.Collections.Concurrent;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;

namespace MeshSignalMonitor;

/// <param name="Strength">Bluetooth signal in dBm, or null for a paired radio that did not show up.</param>
public sealed record FoundRadio(string Name, int? Strength, bool Paired);

/// <summary>Finds MeshCore companion radios over Bluetooth. A radio that is connected to something stays invisible.</summary>
public static class RadioScanner
{
    private const string Prefix = "MeshCore-";

    /// <summary>The radio's own name, without the prefix its Bluetooth name carries.</summary>
    public static string ShortName(string bluetoothName) =>
        bluetoothName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? bluetoothName[Prefix.Length..] : bluetoothName;

    /// <summary>Best match for a name: exact if there is one, otherwise a device containing it.</summary>
    public static T? Match<T>(IReadOnlyList<T> devices, Func<T, string> name, string wanted) where T : class =>
        devices.FirstOrDefault(d => ShortName(name(d)).Equals(ShortName(wanted), StringComparison.OrdinalIgnoreCase))
        ?? devices.FirstOrDefault(d => name(d).Contains(wanted, StringComparison.OrdinalIgnoreCase));

    /// <summary>Names of the MeshCore radios paired with this PC, whether or not they are in range.</summary>
    public static async Task<IReadOnlySet<string>> PairedAsync() =>
        (await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)))
            .Where(d => d.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).Select(d => ShortName(d.Name)).ToHashSet();

    public static async Task<IReadOnlyList<FoundRadio>> ScanAsync(TimeSpan duration)
    {
        var seen = new ConcurrentDictionary<ulong, (string Name, int Strength, bool Uart)>();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, e) =>
        {
            // Name and service can arrive in separate parts, so they are collected per address.
            var uart = e.Advertisement.ServiceUuids.Contains(BleRadio.Service);
            var name = e.Advertisement.LocalName ?? "";
            seen.AddOrUpdate(e.BluetoothAddress, (name, e.RawSignalStrengthInDBm, uart),
                (_, old) => (name.Length > 0 ? name : old.Name, e.RawSignalStrengthInDBm, old.Uart || uart));
        };
        watcher.Start();
        await Task.Delay(duration);
        if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Aborted)
            throw new IOException("Windows could not scan. Is Bluetooth turned on?");
        watcher.Stop();

        var paired = await PairedAsync();

        // Other gadgets use the same UART service, so the name has to fit as well.
        var found = seen.Values.Where(s => s.Uart && s.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            .Select(s => new FoundRadio(ShortName(s.Name), s.Strength, paired.Contains(ShortName(s.Name)))).ToList();
        found.AddRange(paired.Where(n => found.All(f => f.Name != n)).Select(n => new FoundRadio(n, null, true)));
        return found.OrderByDescending(f => f.Strength ?? int.MinValue).ToList();
    }
}
