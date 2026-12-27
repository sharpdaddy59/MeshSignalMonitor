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
try
{
    var store = new RadioStore(folder);
    var radio = store.GetOrAdd(device);
    folder = store.FolderOf(radio);
    recorder = new Recorder(folder, radio.Name, messages);
}
catch (IOException e)
{
    Console.WriteLine($"Cannot open the data folder (is the monitor already running?): {e.Message}");
    return 1;
}
using var _ = recorder;

Console.WriteLine($"Data folder: {Path.GetFullPath(folder)} ({recorder.Packets} packets from earlier runs)");
await new RadioMonitor(device, recorder, interval).RunAsync(stop.Token);
return 0;
