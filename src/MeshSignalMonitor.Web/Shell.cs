using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace MeshSignalMonitor.Web;

/// <summary>
/// The window that shows the dashboard, and the icon in the notification area that stays while the
/// window is closed. Recording goes on until the user chooses Exit.
/// </summary>
internal sealed class Shell : ApplicationContext
{
    public const string Title = "MeshCore Signal Monitor";

    /// <param name="TestRunning">Whether exiting now would cut a test short.</param>
    /// <param name="SessionEnding">Stops recording at once, when Windows is shutting down.</param>
    public sealed record Setup(string FirstPage, string DataFolder, AppSettings Settings, SingleInstance Only,
        Func<bool> TestRunning, Action SessionEnding);

    private readonly Setup _setup;
    private readonly NotifyIcon _tray;
    private readonly MainWindow _window;
    private bool _inBrowser, _asking;

    /// <summary>Shows the window. Completes when the user has chosen to exit.</summary>
    public static Task RunAsync(Setup setup)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using var shell = new Shell(setup);
                Application.Run(shell);
                done.SetResult();
            }
            catch (Exception e) { done.SetException(e); }
        }) { Name = "Window" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private Shell(Setup setup)
    {
        _setup = setup;
        using var icon = typeof(Shell).Assembly.GetManifestResourceStream("app.ico")!;
        var bytes = new byte[icon.Length];
        icon.ReadExactly(bytes);

        _window = new MainWindow(this, new Icon(new MemoryStream(bytes)));
        _tray = new NotifyIcon
        {
            Icon = new Icon(new MemoryStream(bytes), SystemInformation.SmallIconSize),
            Text = Title + " (recording)",
            ContextMenuStrip = Menu(),
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };
        _tray.BalloonTipClicked += (_, _) => Open();
        SystemEvents.SessionEnded += OnSessionEnded;

        _window.Show();
        setup.Only.Woken = () => _window.BeginInvoke(Open);
    }

    private ContextMenuStrip Menu()
    {
        var menu = new ContextMenuStrip();
        var open = menu.Items.Add("Open", null, (_, _) => Open());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add("Open in the browser", null, (_, _) => Browse(_setup.FirstPage));
        menu.Items.Add("Open the data folder", null, (_, _) => Browse(_setup.DataFolder));
        menu.Items.Add(new ToolStripSeparator());

        var closing = new ToolStripMenuItem("When the window is closed");
        (OnClose Choice, string Text)[] choices =
            [(OnClose.Ask, "Ask"), (OnClose.KeepRecording, "Keep recording"), (OnClose.Exit, "Stop recording and exit")];
        foreach (var (choice, text) in choices)
            closing.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) => _setup.Settings.OnClose = choice) { Tag = choice });
        closing.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in closing.DropDownItems) item.Checked = (OnClose)item.Tag! == _setup.Settings.OnClose;
        };
        menu.Items.Add(closing);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Stop recording and exit", null, (_, _) => Exit());
        return menu;
    }

    /// <summary>Brings the dashboard to the front.</summary>
    private void Open()
    {
        if (_inBrowser) { Browse(_setup.FirstPage); return; }
        _window.Show();
        if (_window.WindowState == FormWindowState.Minimized) ShowWindow(_window.Handle, 9); // back to the size it had
        _window.Activate();
    }

    /// <summary>The close button of the window was used.</summary>
    private void CloseRequested()
    {
        switch (_setup.Settings.OnClose)
        {
            case OnClose.KeepRecording: HideWindow(); break;
            case OnClose.Exit: Exit(); break;
            default: Ask(); break;
        }
    }

    private void Ask()
    {
        if (_asking) return;
        var keep = new TaskDialogButton("Keep recording");
        var exit = new TaskDialogButton("Stop and exit");
        var page = new TaskDialogPage
        {
            Caption = Title,
            Heading = "Keep recording in the background?",
            Text = "Recording only goes on while MeshCore Signal Monitor is running. It can stay in the notification area, " +
                   "by the clock. Select its icon there to open this window again, or right-click it to exit.",
            Icon = TaskDialogIcon.Information,
            Buttons = { keep, exit, TaskDialogButton.Cancel },
            DefaultButton = keep,
            AllowCancel = true,
            Verification = new TaskDialogVerificationCheckBox("Don't ask again"),
        };
        _asking = true;
        TaskDialogButton chosen;
        try { chosen = TaskDialog.ShowDialog(_window, page); }
        finally { _asking = false; }
        if (chosen != keep && chosen != exit) return;

        // Remembered only once it is certain the choice goes through.
        var remember = page.Verification.Checked;
        if (chosen == keep)
        {
            if (remember) _setup.Settings.OnClose = OnClose.KeepRecording;
            HideWindow();
        }
        else if (Exit() && remember) _setup.Settings.OnClose = OnClose.Exit;
    }

    private void HideWindow()
    {
        _window.RememberPlace();
        _window.Hide();
    }

    /// <summary>Exits, unless a test is running and the user would rather let it finish.</summary>
    private bool Exit()
    {
        if (_setup.TestRunning())
        {
            var owner = _window.Visible ? _window : null;
            var answer = MessageBox.Show(owner, "A test is running. Exiting stops it for good.\n\nExit anyway?", Title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return false;
        }
        Quit();
        return true;
    }

    private void Quit(bool windowClosing = false)
    {
        if (_window.Exiting) return;
        _window.RememberPlace();
        _window.Exiting = true;
        _tray.Visible = false;
        if (!windowClosing) _window.Close();
        ExitThread();
    }

    /// <summary>Windows is shutting down or signing out, and won't wait long.</summary>
    private void EndNow()
    {
        _setup.SessionEnding();
        Quit(windowClosing: true);
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => _setup.SessionEnding();

    /// <summary>This PC has no WebView2, so the default browser shows the dashboard and only the icon stays.</summary>
    private void UseBrowser(Exception reason)
    {
        Console.WriteLine($"No window, as WebView2 could not start: {reason.Message}");
        _inBrowser = true;
        // Deferred as a whole: this can come while the window is still being shown, and opening the
        // browser lets other window messages through.
        _window.BeginInvoke(() =>
        {
            _window.Hide();
            Browse(_setup.FirstPage);
            _tray.ShowBalloonTip(10000, Title, "The dashboard opened in your browser, as this PC has no WebView2. " +
                "Recording goes on until you right-click this icon and choose to exit.", ToolTipIcon.Info);
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnded -= OnSessionEnded;
            _setup.Only.Woken = null;
            _tray.Dispose();
            _window.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class MainWindow : Form
    {
        private readonly Shell _shell;
        private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
        private Rectangle _normal;

        public bool Exiting;

        public MainWindow(Shell shell, Icon icon)
        {
            _shell = shell;
            Text = Title;
            Icon = icon;
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(480, 360);
            BackColor = Dark ? Color.FromArgb(0x0b, 0x0b, 0x0b) : Color.FromArgb(0xf9, 0xf9, 0xf9); // the page's own
            _web.DefaultBackgroundColor = BackColor;
            Controls.Add(_web);

            var area = Screen.PrimaryScreen!.WorkingArea;
            Size = new Size(Math.Min(1280, area.Width - 80), Math.Min(900, area.Height - 80));
            StartPosition = FormStartPosition.CenterScreen;
            if (shell._setup.Settings.Window is { } place)
            {
                var bounds = new Rectangle(place.X, place.Y, place.Width, place.Height);
                if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(Rectangle.Inflate(bounds, -40, -40))))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = bounds;
                }
                if (place.Maximized) WindowState = FormWindowState.Maximized;
            }
            _normal = Bounds;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var on = Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); // a dark title bar to match
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeshSignalMonitor", "WebView2");
                await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, folder));
            }
            catch (Exception reason) // whatever went wrong, the recording is worth more than the window
            {
                _shell.UseBrowser(reason);
                return;
            }

            var core = _web.CoreWebView2;
            var home = new Uri(_shell._setup.FirstPage);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.DocumentTitleChanged += (_, _) => Text = core.DocumentTitle is { Length: > 0 } title ? title : Title;
            // Links to anywhere else belong in the browser.
            core.NewWindowRequested += (_, args) => { args.Handled = true; Browse(args.Uri); };
            core.NavigationStarting += (_, args) =>
            {
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var to) || to.Authority == home.Authority) return;
                args.Cancel = true;
                if (to.Scheme is "http" or "https") Browse(args.Uri);
            };
            // The page's own Exit button. See app.js.
            core.WebMessageReceived += (_, args) =>
            {
                if (args.TryGetWebMessageAsString() == "exit") BeginInvoke(() => _shell.Exit());
            };
            core.ProcessFailed += (_, args) =>
            {
                Console.WriteLine($"The window's page stopped ({args.ProcessFailedKind}).");
                if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
            };
            core.Navigate(home.AbsoluteUri);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!Exiting)
            {
                if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) _shell.EndNow();
                else
                {
                    e.Cancel = true;
                    BeginInvoke(_shell.CloseRequested); // once this attempt to close is over
                }
            }
            base.OnFormClosing(e);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (WindowState == FormWindowState.Normal) _normal = Bounds;
        }

        public void RememberPlace()
        {
            if (!IsHandleCreated || _shell._inBrowser) return;
            if (WindowState == FormWindowState.Normal) _normal = Bounds;
            _shell._setup.Settings.Window = new WindowPlace(_normal.X, _normal.Y, _normal.Width, _normal.Height,
                WindowState == FormWindowState.Maximized);
        }

        private static bool Dark =>
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
    }

    /// <summary>Tells the user why the program could not start.</summary>
    public static void Tell(string message) => MessageBox.Show(message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    /// <summary>Opens a page or a folder with whatever Windows uses for it.</summary>
    public static void Browse(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { Console.WriteLine($"Could not open {target}: {e.Message}"); }
    }

    /// <summary>Makes Console write to the console the program was started from, if there is one.</summary>
    public static void UseParentConsole() => AttachConsole(-1);

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
