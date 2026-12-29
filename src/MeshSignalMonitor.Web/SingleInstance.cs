using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MeshSignalMonitor.Web;

/// <summary>Makes sure only one copy of the program works on a data folder, since a radio accepts one connection.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _wake;
    private readonly RegisteredWaitHandle _waiting;

    /// <summary>Called when the program was started again, so that the first copy can show itself.</summary>
    public volatile Action? Woken;

    private SingleInstance(EventWaitHandle wake)
    {
        _wake = wake;
        _waiting = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => Woken?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Returns null if another copy already has the folder. That copy is then asked to come to the front.</summary>
    public static SingleInstance? Claim(string dataFolder)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataFolder.TrimEnd('\\', '/').ToUpperInvariant())), 0, 8);
        var wake = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\MeshSignalMonitor-{id}", out var first);
        if (first) return new SingleInstance(wake);

        AllowSetForegroundWindow(-1); // or Windows would only flash its taskbar button
        wake.Set();
        wake.Dispose();
        return null;
    }

    public void Dispose()
    {
        _waiting.Unregister(null);
        _wake.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
