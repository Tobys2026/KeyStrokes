using System.ComponentModel;
using System.Drawing;
using System.Windows;
using WinForms = System.Windows.Forms;
using KeyStrokes.Helpers;
using KeyStrokes.Services;
using KeyStrokes.ViewModels;

namespace KeyStrokes;

public partial class App : Application
{
    private const string MutexName = "KeyStrokes.SingleInstance.6b1f";
    private const string ShowEventName = "KeyStrokes.ShowWindow.6b1f";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showEventWait;
    private TrackingService? _tracking;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;

    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _pauseResumeItem;
    private TrayIconSet? _trayIcons;
    private bool _explicitExit;
    private bool _errorDialogOpen;
    private bool _firstHideBalloonShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Before any window exists, so the brushes are still changeable.
        Helpers.GradientMotion.Start(this);

        // Single instance — a second launch brings up the running window and bows out.
        _instanceMutex = new Mutex(true, MutexName, out bool isNew);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!isNew)
        {
            _showEvent.Set();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (_errorDialogOpen) return; // a repeating error must not stack dialogs
            _errorDialogOpen = true;
            try
            {
                MessageBox.Show("An unexpected error occurred:\n\n" + args.Exception.Message,
                    "KeyStrokes", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { _errorDialogOpen = false; }
        };

        try
        {
            StartApp();
        }
        catch (Exception ex)
        {
            // Without this the process would linger with no window, blocking later launches.
            // No save here: whatever is on disk is better than a half-started state.
            _explicitExit = true;
            _viewModel?.StopClock();
            RemoveTray();
            _tracking?.Dispose();
            MessageBox.Show("KeyStrokes could not start:\n\n" + ex.Message,
                "KeyStrokes", MessageBoxButton.OK, MessageBoxImage.Error);
            ReleaseInstance();
            Shutdown(1);
        }
    }

    private void StartApp()
    {
        _tracking = new TrackingService();
        _tracking.Initialize();

        _viewModel = new MainViewModel(_tracking);
        _viewModel.ExitRequested += ExitApp;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.StatusKind) or nameof(MainViewModel.StatusText))
                UpdateTrayState();
        };
        _tracking.StateChanged += OnTrackingStateChanged;

        _mainWindow = new MainWindow { DataContext = _viewModel };
        _mainWindow.Closing += OnMainWindowClosing;

        SetupTray();

        // Logoff/shutdown: commit before returning, because WPF exits right afterwards.
        SessionEnding += (_, __) => StopAndSave(TimeSpan.FromSeconds(3));

        _mainWindow.Show();
        _viewModel.StartClock();

        _showEventWait = ThreadPool.RegisterWaitForSingleObject(_showEvent!,
            (_, __) => Dispatcher.BeginInvoke(ShowMainWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        if (_tracking.Storage.LoadWarning is { } warning)
            MessageBox.Show(warning, "KeyStrokes", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SetupTray()
    {
        Icon icon;
        try
        {
            var exe = Environment.ProcessPath ?? System.Reflection.Assembly.GetEntryAssembly()!.Location;
            icon = Icon.ExtractAssociatedIcon(exe) ?? SystemIcons.Application;
        }
        catch
        {
            icon = SystemIcons.Application;
        }

        var menu = new WinForms.ContextMenuStrip
        {
            BackColor = Color.FromArgb(26, 32, 46),
            ForeColor = Color.FromArgb(230, 234, 245),
            Renderer = new TrayMenuRenderer(),
        };

        var showItem = new WinForms.ToolStripMenuItem("Show KeyStrokes", null, (_, __) => ShowMainWindow());
        showItem.Font = new Font(showItem.Font, System.Drawing.FontStyle.Bold);

        _pauseResumeItem = new WinForms.ToolStripMenuItem("Pause tracking", null, (_, __) =>
        {
            if (_viewModel != null) _viewModel.IsTrackingEnabled = !_viewModel.IsTrackingEnabled;
        });

        var exitItem = new WinForms.ToolStripMenuItem("Exit", null, (_, __) => ExitApp());

        menu.Items.Add(showItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_pauseResumeItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcons = new TrayIconSet(icon);
        _tray = new WinForms.NotifyIcon
        {
            Icon = _trayIcons.For("off"),
            Visible = true,
            Text = "KeyStrokes",
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, __) => ShowMainWindow();

        UpdateTrayState();
    }

    private void OnTrackingStateChanged()
    {
        var disp = Dispatcher;
        if (!disp.CheckAccess()) disp.BeginInvoke(UpdateTrayState);
        else UpdateTrayState();
    }

    private void UpdateTrayState()
    {
        if (_viewModel == null || _tray == null || _trayIcons == null) return;

        if (_pauseResumeItem != null)
        {
            _pauseResumeItem.Text = _viewModel.IsTrackingEnabled ? "Pause tracking" : "Resume tracking";
            // On a fresh install capture starts only from the first-run screen.
            _pauseResumeItem.Enabled = !_viewModel.NeedsFirstRun;
        }

        _tray.Icon = _trayIcons.For(_viewModel.StatusKind);
        // NotifyIcon tooltip text is limited to 63 chars.
        _tray.Text = $"KeyStrokes — {_viewModel.StatusText}";
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null || _explicitExit) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
    }

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_explicitExit) return;

        var settings = _tracking?.Settings;
        // Before Start has been pressed there is nothing to keep running.
        if (settings == null || (settings.HasStarted && settings.MinimizeToTrayOnClose))
        {
            // Hide to tray instead of exiting.
            e.Cancel = true;
            _mainWindow?.Hide();

            if (!_firstHideBalloonShown && _tray != null)
            {
                _firstHideBalloonShown = true;
                _tray.BalloonTipTitle = "Still running";
                _tray.BalloonTipText = "KeyStrokes is still running in the tray. Right-click the icon to pause or exit.";
                _tray.ShowBalloonTip(3000);
            }
        }
        else
        {
            ExitApp();
        }
    }

    private void ExitApp()
    {
        if (_explicitExit) return;
        StopAndSave(TimeSpan.FromSeconds(5));

        try { _mainWindow?.Close(); } catch { }

        ReleaseInstance();
        Shutdown();
    }

    private void StopAndSave(TimeSpan saveTimeout)
    {
        if (_explicitExit) return;
        _explicitExit = true;

        _viewModel?.StopClock();
        RemoveTray();

        try { _tracking?.Shutdown(saveTimeout); }
        catch { /* never block shutdown on an error */ }
        _tracking?.Dispose();
    }

    private void RemoveTray()
    {
        if (_tray == null) return;
        _tray.Visible = false;
        _tray.Dispose();
        _tray = null;
        _trayIcons?.Dispose();
        _trayIcons = null;
    }

    private void ReleaseInstance()
    {
        _showEventWait?.Unregister(null);
        _showEvent?.Dispose();
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
    }
}
