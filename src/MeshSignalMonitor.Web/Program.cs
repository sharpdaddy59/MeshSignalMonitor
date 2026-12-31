using MeshSignalMonitor;
using MeshSignalMonitor.Web;
using MeshSignalMonitor.Web.Components;

const string Usage = "Options: --device <name> --data <folder> --port <number> --lan --no-radio --no-window --no-browser";
string[] flags = ["--lan", "--no-browser", "--no-radio", "--no-window"];
string? device = null;
var folder = Path.Combine(Environment.CurrentDirectory, "data");
var port = 5080;
var lan = args.Contains("--lan");
var window = !args.Contains("--no-window");
var options = args.Where(a => !flags.Contains(a)).ToArray();

// The program has no console of its own. Without a window, it writes to the one it was started from.
if (!window) Shell.UseParentConsole();

for (var i = 0; i < options.Length; i += 2)
{
    var value = i + 1 < options.Length ? options[i + 1] : null;
    switch (options[i])
    {
        case "--device" when value is not null: device = value; break;
        case "--data" when value is not null: folder = value; break;
        case "--port" when int.TryParse(value, out var p) && p is > 0 and < 65536: port = p; break;
        default: return Fail(Usage);
    }
}
folder = Path.GetFullPath(folder);

// Starting it again only brings the window that is already open to the front.
using var only = window ? SingleInstance.Claim(folder) : null;
if (window && only is null) return 0;

RadioStore store;
try { store = new RadioStore(folder); }
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    return Fail($"Cannot use the data folder {folder}: {e.Message}");
}
if (window) Console.SetOut(new LogFile(Path.Combine(folder, "monitor.log")));

if (device is not null) store.SetConnect(store.GetOrAdd(device).Name, true);
await using var hub = new RadioHub(store);
await using var tests = new TestRunner(hub, folder); // closes before the hub does
var markers = new MarkerLog(folder);
try { await hub.StartAsync(connect: !args.Contains("--no-radio")); }
catch (IOException e)
{
    return Fail($"Cannot open the data folder (is the monitor already running?): {e.Message}");
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseStaticWebAssets();
builder.WebHost.UseUrls($"http://{(lan ? "*" : "localhost")}:{port}");
builder.Configuration["AllowedHosts"] = lan ? "*" : "localhost";
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(3)); // pages still open don't hold up exiting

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
try { await app.StartAsync(); }
catch (IOException e)
{
    return Fail($"Could not start the web page: {e.Message}");
}
Console.WriteLine($"MeshCore Signal Monitor {AppVersion.Text}");

if (window)
{
    // Also run when Windows shuts down, which leaves no time for the usual way out.
    var stop = new Lazy<Task>(() => Task.Run(async () =>
    {
        await app.StopAsync();
        await tests.DisposeAsync();
        await hub.DisposeAsync();
    }));
    await Shell.RunAsync(new Shell.Setup(firstPage, folder, new AppSettings(folder), only!, () => tests.Current is not null,
        () => stop.Value.Wait(TimeSpan.FromSeconds(4))));
    await stop.Value;
    Console.WriteLine("Stopped.");
}
else
{
    Console.WriteLine($"Dashboard: {address}  (press Ctrl+C to stop)");
    if (!args.Contains("--no-browser")) Shell.Browse(firstPage);
    await app.WaitForShutdownAsync();
}
return 0;

int Fail(string message)
{
    if (window) Shell.Tell(message); else Console.WriteLine(message);
    return 1;
}
