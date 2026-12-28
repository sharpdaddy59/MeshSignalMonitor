using System.Diagnostics;
using MeshSignalMonitor;
using MeshSignalMonitor.Web;
using MeshSignalMonitor.Web.Components;

string[] flags = ["--lan", "--no-browser", "--no-radio"];
string? device = null;
var folder = Path.Combine(Environment.CurrentDirectory, "data");
var port = 5080;
var lan = args.Contains("--lan");
var options = args.Where(a => !flags.Contains(a)).ToArray();

for (var i = 0; i < options.Length; i += 2)
{
    var value = i + 1 < options.Length ? options[i + 1] : null;
    switch (options[i])
    {
        case "--device" when value is not null: device = value; break;
        case "--data" when value is not null: folder = value; break;
        case "--port" when int.TryParse(value, out var p) && p is > 0 and < 65536: port = p; break;
        default:
            Console.WriteLine("Options: --device <name> --data <folder> --port <number> --lan --no-browser --no-radio");
            return 1;
    }
}

var store = new RadioStore(folder);
if (device is not null) store.SetConnect(store.GetOrAdd(device).Name, true);
await using var hub = new RadioHub(store);
await using var tests = new TestRunner(hub, folder); // closes before the hub does
var markers = new MarkerLog(folder);
try { await hub.StartAsync(connect: !args.Contains("--no-radio")); }
catch (IOException e)
{
    Console.WriteLine($"Cannot open the data folder (is the monitor already running?): {e.Message}");
    return 1;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseStaticWebAssets();
builder.WebHost.UseUrls($"http://{(lan ? "*" : "localhost")}:{port}");
builder.Configuration["AllowedHosts"] = lan ? "*" : "localhost";
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(hub);
builder.Services.AddSingleton(tests);
builder.Services.AddSingleton(markers);
builder.Services.AddScoped<Selection>();
builder.Services.AddSingleton<Feed>();
builder.Services.AddHostedService(s => s.GetRequiredService<Feed>());

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

var address = $"http://localhost:{port}";
var firstPage = store.Radios.Count == 0 ? address + "/radios" : address;
app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"Mesh Signal Monitor {AppVersion.Text}");
    Console.WriteLine($"Dashboard: {address}  (press Ctrl+C to stop)");
    if (!args.Contains("--no-browser"))
        Process.Start(new ProcessStartInfo(firstPage) { UseShellExecute = true });
});

try { await app.RunAsync(); }
catch (IOException e)
{
    Console.WriteLine($"Could not start the web page: {e.Message}");
    return 1;
}
return 0;
