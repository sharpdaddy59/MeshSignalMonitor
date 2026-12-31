using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace MeshSignalMonitor;

/// <summary>One Bluetooth session with a MeshCore companion radio. Each notification is one protocol frame.</summary>
public static class BleRadio
{
    internal static readonly Guid Service = new("6E400001-B5A3-F393-E0A9-E50E24DCCA9E");
    private static readonly Guid Write = new("6E400002-B5A3-F393-E0A9-E50E24DCCA9E");
    private static readonly Guid Notify = new("6E400003-B5A3-F393-E0A9-E50E24DCCA9E");

    private const byte CmdAppStart = 1, CmdSendChannelText = 3, CmdGetContacts = 4, CmdGetDeviceTime = 5, CmdDeviceQuery = 22, CmdGetChannel = 31;
    private const byte RespOk = 0, RespError = 1, RespSelfInfo = 5, RespDeviceInfo = 13;
    private const byte RespContact = 3, RespEndOfContacts = 4, RespChannelInfo = 18;
    private const int ChannelSlots = 40; // slots past the radio's limit just return an error
    private const byte PushLogRxData = 0x88, PushControlData = 0x8E;

    /// <param name="ready">Called once the radio can be asked to send.</param>
    /// <param name="listening">Called on connecting and whenever the radio proves it is still there.</param>
    /// <summary>Connects and records until the link drops (throws) or cancellation.</summary>
    public static async Task RunAsync(string deviceName, Recorder recorder, Action<string> listening, Action<RadioLink> ready, CancellationToken stop)
    {
        var paired = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        var info = RadioScanner.Match(paired.ToList(), d => d.Name, deviceName)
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
        string? sender = null;
        int? idBytes = null;
        Position? position = null;
        TaskCompletionSource<byte[]>? answer = null; // set while a message or ping waits for the radio's OK
        uint pingTag = 0; // not 0 while answers to a ping are awaited
        var pingReplies = new List<PingReply>();
        void OnFrame(GattCharacteristic _, GattValueChangedEventArgs args)
        {
            Interlocked.Exchange(ref lastFrame, Environment.TickCount64);
            try
            {
                var frame = args.CharacteristicValue.ToArray();
                Handle(frame, recorder);
                if (frame is [RespEndOfContacts, ..]) contactsDone.TrySetResult();
                if (frame is [RespOk or RespError, ..]) Volatile.Read(ref answer)?.TrySetResult(frame);
                if (frame is [PushControlData, ..] && Volatile.Read(ref pingTag) is not 0 and var tag && Ping.TryReadReply(frame, tag) is { } reply)
                    lock (pingReplies)
                        if (!pingReplies.Exists(r => r.Id == reply.Id)) pingReplies.Add(reply);
                sender = ReadSender(frame) ?? sender;
                position = ReadPosition(frame) ?? position;
                idBytes = ReadIdBytes(frame) ?? idBytes;
            }
            catch (Exception e) { recorder.Say($"Error handling a frame: {e.Message}"); }
        }

        tx.ValueChanged += OnFrame;
        try
        {
            Check(await tx.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify), "subscribe (is the radio paired with its PIN?)");

            await SendAsync(rx, [CmdAppStart, 0, 0, 0, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes("SignalMonitor")]);
            await Task.Delay(1000, stop);
            await SendAsync(rx, [CmdDeviceQuery, 3]);
            await Task.Delay(300, stop);
            await SendAsync(rx, [CmdGetContacts]);
            recorder.Say($"Connected to {info.Name}. Listening.");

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

            // From here on nothing else is answered with a bare OK or error, so one that arrives is about what was just asked.
            async Task ConfirmedAsync(byte[] frame, string what, string refused)
            {
                try
                {
                    var waiting = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Volatile.Write(ref answer, waiting);
                    await SendAsync(rx, frame);
                    var reply = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), stop);
                    if (reply[0] != RespOk) throw new IOException($"The radio refused the {what} (error {(reply.Length > 1 ? reply[1] : 0)}).{refused}");
                }
                catch (TimeoutException) { throw new IOException($"The radio didn't confirm the {what}. It may or may not have been sent."); }
                finally { Volatile.Write(ref answer, null); }
            }
            Task TransmitAsync(byte slot, DateTimeOffset stamp, string text) => ConfirmedAsync(ChannelTextFrame(slot, stamp, text), "message", "");
            async Task<IReadOnlyList<PingReply>> PingAsync(TimeSpan listen)
            {
                var tag = (uint)Random.Shared.Next(1, int.MaxValue);
                lock (pingReplies) pingReplies.Clear();
                Volatile.Write(ref pingTag, tag);
                try
                {
                    await ConfirmedAsync(Ping.Request(tag), "ping", " Its firmware may be too old for pings.");
                    await Task.Delay(listen, stop);
                    lock (pingReplies) return pingReplies.OrderByDescending(r => r.HeardUs).ToList();
                }
                finally { Volatile.Write(ref pingTag, 0); }
            }
            if (sender is not null) ready(new RadioLink(sender, idBytes, TransmitAsync) { Position = position, SendPing = PingAsync });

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

    /// <summary>code, text type (0 = plain), slot, timestamp[4], text</summary>
    public static byte[] ChannelTextFrame(byte slot, DateTimeOffset stamp, string text) =>
        [CmdSendChannelText, 0, slot, .. BitConverter.GetBytes((uint)stamp.ToUnixTimeSeconds()), .. Encoding.UTF8.GetBytes(text)];

    /// <summary>The radio's own name, which ends its answer to the greeting.</summary>
    public static string? ReadSender(byte[] frame) =>
        frame is [RespSelfInfo, ..] && frame.Length > 58 ? Encoding.UTF8.GetString(frame, 58, frame.Length - 58).TrimEnd('\0') : null;

    /// <summary>Where the radio says it is, from the same answer: code, type, power[2], public key[32], latitude[4], longitude[4], ...</summary>
    public static Position? ReadPosition(byte[] frame) =>
        frame is [RespSelfInfo, ..] && frame.Length >= 44 ? Position.From(BitConverter.ToInt32(frame, 36), BitConverter.ToInt32(frame, 40)) : null;

    /// <summary>Bytes per router ID in packets the radio sends. Firmware too old to say so doesn't report it.</summary>
    public static int? ReadIdBytes(byte[] frame) =>
        frame is [RespDeviceInfo, >= 10, ..] && frame.Length > 81 && frame[81] < 3 ? frame[81] + 1 : null;

    private static void Handle(byte[] frame, Recorder recorder)
    {
        if (frame.Length == 0) return;
        switch (frame[0])
        {
            case PushLogRxData when frame.Length > 3:
                recorder.Record(DateTimeOffset.Now, (sbyte)frame[1] / 4.0, (sbyte)frame[2], frame[3..]);
                break;

            // code, public key[32], type, flags, path length, path[64], name[32], last advert[4], latitude[4], longitude[4], ...
            case RespContact when frame.Length >= 132:
                var name = frame.AsSpan(100, 32);
                var end = name.IndexOf((byte)0);
                recorder.Learn(new Node(Convert.ToHexStringLower(frame, 1, 32), (NodeType)frame[33],
                    Encoding.UTF8.GetString(end < 0 ? name : name[..end]),
                    frame.Length >= 144 ? Position.From(BitConverter.ToInt32(frame, 136), BitConverter.ToInt32(frame, 140)) : null));
                break;

            // code, slot, name[32], key[16]
            case RespChannelInfo when frame.Length >= 50:
                var label = frame.AsSpan(2, 32);
                var length = label.IndexOf((byte)0);
                recorder.SetChannel(frame[1], Encoding.UTF8.GetString(length < 0 ? label : label[..length]), frame[34..50]);
                break;

            case RespEndOfContacts:
                recorder.Say("Contact list received.");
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
