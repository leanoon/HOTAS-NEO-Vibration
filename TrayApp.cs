using UiTimer = System.Windows.Forms.Timer;

namespace NeoHaptics;

internal sealed record TrayStatus(bool SimConnected, bool FlightActive, bool DeviceOpen, bool DeviceReady,
    int OutputPercent, string? Failure = null, bool Testing = false);

internal sealed class TrayApp : ApplicationContext
{
    private readonly SettingsWindow _window;
    private readonly NotifyIcon _tray;
    private readonly Icon _image;
    private readonly ContextMenuStrip _menu = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly UiTimer _refresh = new() { Interval = 400 };
    private readonly Task _worker;
    private TrayStatus _status = new(false, false, false, false, 0);
    private bool _quitting;
    private bool _autoExitOffered;
    private bool _disposed;

    public TrayApp(string path, Settings settings, string json, Action<string> log)
    {
        var preview = new VibrationPreview();
        _image = LoadTrayIcon();
        _window = new(path, settings, json, preview) { Icon = _image };
        _window.ShowStatus(_status);
        nint owner = _window.Handle;

        ToolStripItem settingsItem = _menu.Items.Add(_window.Texts.OpenSettings, null, (_, _) => OpenSettings());
        ToolStripItem aboutItem = _menu.Items.Add(_window.Texts.About, null, (_, _) => _window.OpenAbout());
        ToolStripItem exitItem = _menu.Items.Add(_window.Texts.Exit, null, Exit);
        _tray = new() { Icon = _image, Text = _window.Texts.Title, ContextMenuStrip = _menu, Visible = true };
        _window.DisplayLanguageChanged += () =>
        {
            settingsItem.Text = _window.Texts.OpenSettings;
            aboutItem.Text = _window.Texts.About;
            exitItem.Text = _window.Texts.Exit;
            _tray.Text = _window.Texts.Title;
        };
        _tray.DoubleClick += (_, _) => OpenSettings();
        _refresh.Tick += (_, _) =>
        {
            TrayStatus current = Volatile.Read(ref _status);
            _tray.Text = _window.Texts.Describe(current);
            if (_window.Visible)
            {
                _window.ShowStatus(current);
                _window.RefreshSettings();
            }
            if (!_quitting && !_autoExitOffered && current.Failure is null && _worker!.IsCompletedSuccessfully)
            {
                _autoExitOffered = true;
                Exit(this, EventArgs.Empty);
            }
        };
        _refresh.Start();

        _worker = Task.Run(() =>
        {
            try
            {
                Program.Run(path, settings, json, false, 0, log, _stop.Token, owner,
                    status => Volatile.Write(ref _status, status), preview);
            }
            catch (Exception ex)
            {
                log(ex.ToString());
                Volatile.Write(ref _status, new(false, false, false, false, 0, ex.Message));
            }
        });
    }

    private void OpenSettings()
    {
        if (_quitting)
        {
            return;
        }
        _window.RefreshSettings();
        _window.ShowStatus(Volatile.Read(ref _status));
        _window.Show();
        _window.WindowState = FormWindowState.Normal;
        _window.Activate();
    }

    private async void Exit(object? sender, EventArgs e)
    {
        if (_quitting)
        {
            return;
        }
        _window.StopPreview();
        if (!_window.SavePending() && MessageBox.Show(_window.Texts.Discard, _window.Texts.Title,
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        _quitting = true;
        _refresh.Stop();
        _stop.Cancel();
        await _worker;
        _tray.Visible = false;
        _window.CloseForExit();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _stop.Cancel();
            _refresh.Dispose();
            _tray.Dispose();
            _menu.Dispose();
            _window.Dispose();
            _image.Dispose();
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Icon LoadTrayIcon()
    {
        using Stream source = typeof(TrayApp).Assembly.GetManifestResourceStream("NeoHaptics.HotasNeo.ico")
            ?? throw new InvalidDataException("The HOTAS NEO tray icon resource is missing.");
        using var icon = new Icon(source, SystemInformation.SmallIconSize);
        return (Icon)icon.Clone();
    }
}
