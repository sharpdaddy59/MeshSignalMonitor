using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace MeshSignalMonitor;

/// <summary>One Bluetooth session with a MeshCore companion radio. Each notification is one protocol frame.</summary>
public static class BleRadio
{
    private static readonly Guid Service = new("6E400001-B5A3-F393-E0A9-E50E24DCCA9E");
    private static readonly Guid Write = new("6E400002-B5A3-F393-E0A9-E50E24DCCA9E");
    private static readonly Guid Notify = new("6E400003-B5A3-F393-E0A9-E50E24DCCA9E");

    private const byte CmdAppStart = 1, CmdGetContacts = 4, CmdGetDeviceTime = 5, CmdGetChannel = 31;
    private const byte RespContact = 3, RespEndOfContacts = 4, RespChannelInfo = 18;
    private const int ChannelSlots = 40; // slots past the radio's limit just return an error
    private const byte PushLogRxData = 0x88;

    /// <param name="listening">Called on connecting and whenever the radio proves it is still there.</param>
    /// <summary>Connects and records until the link drops (throws) or cancellation.</summary>
    public static async Task RunAsync(string deviceName, Recorder recorder, Action<string> listening, CancellationToken stop)
    {
        var paired = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        var info = paired.FirstOrDefault(d => d.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException($"No paired device matching '{deviceName}'. Paired: {string.Join(", ", paired.Select(d => d.Name))}");

        using var device = await BluetoothLEDevice.FromIdAsync(info.Id)
            ?? throw new IOException("Windows could not open the device.");
        var services = await device.GetGattServicesForUuidAsync(Service, BluetoothCacheMode.Uncached);
        Check(services.Status, "find the UART service (radio off or out of range?)");
        using var service = services.Services.Count > 0 ? services.Services[0] : throw new IOException("No UART service.");

        var tx = await CharacteristicAsync(service, Notify);
        var rx = await CharacteristicAsync(service, Write);

        long lastFrame = Environment.TickCount64;
        var contactsDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            Interlocked.Exchange(ref lastFrame, Environment.TickCount64);
            try
            {
                var frame = args.CharacteristicValue.ToArray();
                Handle(frame, recorder);
                if (frame is [RespEndOfContacts, ..]) contactsDone.TrySetResult();
            }
            catch (Exception e) { Console.WriteLine($"Error handling a frame: {e.Message}"); }
        }

        tx.ValueChanged += OnFrame;
        try
        {
            Check(await tx.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify), "subscribe (is the radio paired with its PIN?)");

            await SendAsync(rx, [CmdAppStart, 0, 0, 0, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes("SignalMonitor")]);
            await Task.Delay(1000, stop);
            await SendAsync(rx, [CmdGetContacts]);
            Console.WriteLine($"Connected to {info.Name}. Listening; press Ctrl+C to stop.");

            listening(info.Name);

            // The radio is busy until the contact list has been sent, which takes a while over Bluetooth.
            await Task.WhenAny(contactsDone.Task, Task.Delay(TimeSpan.FromMinutes(2), stop));
            stop.ThrowIfCancellationRequested();
            for (byte slot = 0; slot < ChannelSlots; slot++)
            {
                await SendAsync(rx, [CmdGetChannel, slot]);
                await Task.Delay(100, stop);
            }
            await Task.Delay(1000, stop);
            recorder.ChannelsLoaded();
            listening(info.Name);

            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stop);
                if (device.ConnectionStatus != BluetoothConnectionStatus.Connected)
                    throw new IOException("Bluetooth link dropped.");

                // A quiet mesh and a dead link look the same, so ask for something that must be answered.
                var asked = Environment.TickCount64;
                await SendAsync(rx, [CmdGetDeviceTime]);
                await Task.Delay(TimeSpan.FromSeconds(10), stop);
                if (Interlocked.Read(ref lastFrame) < asked)
                    throw new IOException("Radio stopped responding.");
                listening(info.Name);
            }
        }
        finally
        {
            tx.ValueChanged -= OnFrame;
        }
    }

    private static void Handle(byte[] frame, Recorder recorder)
    {
        if (frame.Length == 0) return;
        switch (frame[0])
        {
            case PushLogRxData when frame.Length > 3:
                recorder.Record(DateTimeOffset.Now, (sbyte)frame[1] / 4.0, (sbyte)frame[2], frame[3..]);
                break;

            // code, public key[32], type, flags, path length, path[64], name[32], ...
            case RespContact when frame.Length >= 132:
                var name = frame.AsSpan(100, 32);
                var end = name.IndexOf((byte)0);
                recorder.Learn(new Node(Convert.ToHexStringLower(frame, 1, 32), (NodeType)frame[33],
                    Encoding.UTF8.GetString(end < 0 ? name : name[..end])));
                break;

            // code, slot, name[32], key[16]
            case RespChannelInfo when frame.Length >= 50:
                var label = frame.AsSpan(2, 32);
                var length = label.IndexOf((byte)0);
                recorder.SetChannel(frame[1], Encoding.UTF8.GetString(length < 0 ? label : label[..length]), frame[34..50]);
                break;

            case RespEndOfContacts:
                Console.WriteLine("Contact list received.");
                recorder.Save();
                break;
        }
    }

    private static async Task<GattCharacteristic> CharacteristicAsync(GattDeviceService service, Guid uuid)
    {
        var result = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached);
        Check(result.Status, "read the service");
        if (result.Characteristics.Count == 0) throw new IOException($"Characteristic {uuid} is missing.");
        var characteristic = result.Characteristics[0];
        characteristic.ProtectionLevel = GattProtectionLevel.EncryptionAndAuthenticationRequired;
        return characteristic;
    }

    private static async Task SendAsync(GattCharacteristic characteristic, byte[] frame) =>
        Check(await characteristic.WriteValueAsync(frame.AsBuffer(), GattWriteOption.WriteWithResponse), "send to the radio");

    private static void Check(GattCommunicationStatus status, string action)
    {
        if (status != GattCommunicationStatus.Success)
            throw new IOException($"Could not {action}: {status}.");
    }
}
