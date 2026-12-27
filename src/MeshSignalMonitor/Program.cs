using System.Runtime.InteropServices;
using MeshSignalMonitor;

var device = "KBBM7257";
var folder = Path.Combine(Environment.CurrentDirectory, "data");
var interval = TimeSpan.FromMinutes(5);
var messages = !args.Contains("--no-messages");
var options = args.Where(a => a != "--no-messages").ToArray();

for (var i = 0; i < options.Length; i += 2)
{
    var value = i + 1 < options.Length ? options[i + 1] : null;
    switch (options[i])
    {
        case "--device" when value is not null: device = value; break;
        case "--data" when value is not null: folder = value; break;
        case "--minutes" when double.TryParse(value, out var m) && m > 0: interval = TimeSpan.FromMinutes(m); break;
        default:
            Console.WriteLine("Options: --device <name> --data <folder> --minutes <summary interval> --no-messages");
            return 1;
    }
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

Recorder recorder;
try { recorder = new Recorder(folder, messages); }
catch (IOException e)
{
    Console.WriteLine($"Cannot open the data folder (is the monitor already running?): {e.Message}");
    return 1;
}
using var _ = recorder;

// Keep the PC from sleeping while monitoring; lasts as long as this thread.
NativeMethods.SetThreadExecutionState(0x80000000 | 0x00000001);

Console.WriteLine($"Data folder: {Path.GetFullPath(folder)} ({recorder.Packets} packets from earlier runs)");
recorder.Save();

var saving = Task.Run(async () =>
{
    using var timer = new PeriodicTimer(interval);
    try { while (await timer.WaitForNextTickAsync(stop.Token)) recorder.Save(); }
    catch (OperationCanceledException) { }
});

while (!stop.IsCancellationRequested)
{
    try
    {
        await BleRadio.RunAsync(device, recorder, stop.Token);
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        break;
    }
    catch (Exception e)
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {e.Message} Retrying in 15 s.");
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop.Token); }
        catch (OperationCanceledException) { break; }
    }
}

await saving;
recorder.Save();
return 0;

internal static partial class NativeMethods
{
    [DllImport("kernel32.dll")]
    internal static extern uint SetThreadExecutionState(uint flags);
}
