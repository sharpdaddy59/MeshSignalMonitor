using System.Text;

namespace MeshSignalMonitor.Web;

/// <summary>
/// Takes the place of the console while the program runs in a window: what would have been printed
/// goes to a file. At 2 MB the file becomes "<name>.old" and a new one is started.
/// </summary>
internal sealed class LogFile(string path) : TextWriter
{
    private const long Limit = 2_000_000;
    private StreamWriter? _file;
    private bool _midLine;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value) => Write(value.ToString());

    public override void WriteLine(string? value) => Write(value + Environment.NewLine);

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        try
        {
            if (_file is { BaseStream.Length: > Limit } && !_midLine)
            {
                _file.Dispose();
                _file = null;
                File.Move(path, path + ".old", overwrite: true);
            }
            _file ??= new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
            if (!_midLine) _file.Write($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  ");
            _file.Write(value);
            _midLine = !value.EndsWith('\n');
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A log that can't be written must not stop the recording.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _file?.Dispose();
        base.Dispose(disposing);
    }
}
