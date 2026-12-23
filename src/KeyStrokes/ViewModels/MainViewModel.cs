using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KeyStrokes.Helpers;
using KeyStrokes.Models;
using KeyStrokes.Services;
using KeyStrokes.Views;

namespace KeyStrokes.ViewModels;

/// <summary>The shell view model: navigation, the master toggle, live status,
/// the polling clock that drives all live updates, and the data-management commands.</summary>
public sealed class MainViewModel : ObservableObject
{
    private static readonly TimeSpan VisibleInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(2);

    private readonly TrackingService _tracking;
    private readonly DispatcherTimer _clock;
    private readonly DispatcherTimer _toastTimer;
    private long _tickCount;
    private bool _windowVisible = true;

    public MainViewModel(TrackingService tracking)
    {
        _tracking = tracking;

        Heatmap = new HeatmapViewModel(tracking);
        Dashboard = new DashboardViewModel(tracking, Heatmap);
        Breakdown = new BreakdownViewModel(tracking);
        History = new HistoryViewModel(tracking);
        Settings = new SettingsViewModel(tracking);

        Pages = new ObservableCollection<PageViewModel> { Dashboard, Breakdown, History, Settings };

        NavigateCommand = new RelayCommand(p => { if (p is PageViewModel vm) CurrentPage = vm; });
        ToggleTrackingCommand = new RelayCommand(() => IsTrackingEnabled = !IsTrackingEnabled);
        StartRecordingCommand = new RelayCommand(StartRecording);
        ClearSessionCommand = new RelayCommand(ClearSession);
        ClearAllCommand = new RelayCommand(ClearAll);
        ExportCsvCommand = new RelayCommand(ExportCsv);
        ExportJsonCommand = new RelayCommand(ExportJson);
        DismissToastCommand = new RelayCommand(() => ToastMessage = string.Empty);
        ShowExportCommand = new RelayCommand(ShowExport);
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke());

        _currentPage = Dashboard;
        _currentPage.IsSelected = true;

        _tracking.StateChanged += OnServiceStateChanged;
        SyncStatus();

        _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = VisibleInterval };
        _clock.Tick += OnTick;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _toastTimer.Tick += (_, _) => ToastMessage = string.Empty;
    }

    // ---- Pages / navigation ---------------------------------------------
    public ObservableCollection<PageViewModel> Pages { get; }
    public DashboardViewModel Dashboard { get; }
    public BreakdownViewModel Breakdown { get; }
    public HeatmapViewModel Heatmap { get; }
    public HistoryViewModel History { get; }
    public SettingsViewModel Settings { get; }

    private PageViewModel _currentPage;
    public PageViewModel CurrentPage
    {
        get => _currentPage;
        set
        {
            if (_currentPage == value) return;
            _currentPage.IsSelected = false;
            _currentPage = value;
            _currentPage.IsSelected = true;
            _tickCount = 0;
            OnPropertyChanged();
            _currentPage.OnActivated();
        }
    }

    public ICommand NavigateCommand { get; }
    public ICommand ToggleTrackingCommand { get; }
    public ICommand StartRecordingCommand { get; }
    public ICommand ClearSessionCommand { get; }
    public ICommand ClearAllCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand DismissToastCommand { get; }
    public ICommand ShowExportCommand { get; }
    public ICommand ExitCommand { get; }

    public event Action? ExitRequested;

    // ---- First run -------------------------------------------------------
    /// <summary>True on a fresh install until Start is pressed; nothing is captured meanwhile.</summary>
    public bool NeedsFirstRun => !_tracking.Settings.HasStarted;

    public string DataFilePath => _tracking.Storage.DataFilePath;

    private void StartRecording(object? _)
    {
        _tracking.Settings.HasStarted = true;
        _tracking.SetTrackingEnabled(true); // persists both settings
        OnPropertyChanged(nameof(NeedsFirstRun));
        SyncStatus();
        CurrentPage.Refresh();
    }

    // ---- Master toggle & status -----------------------------------------
    public bool IsTrackingEnabled
    {
        get => _tracking.IsTrackingEnabled;
        set
        {
            if (_tracking.IsTrackingEnabled == value) return;
            // Only the first-run screen's Start button may begin capture on a fresh install.
            if (!NeedsFirstRun) _tracking.SetTrackingEnabled(value);
            OnPropertyChanged();
            SyncStatus();
        }
    }

    private string _statusText = string.Empty;
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    private string _statusDetail = string.Empty;
    public string StatusDetail { get => _statusDetail; set => SetProperty(ref _statusDetail, value); }

    // "active" | "off" | "excluded" | "error" — drives the status styling and tray icon.
    private string _statusKind = "off";
    public string StatusKind { get => _statusKind; set => SetProperty(ref _statusKind, value); }

    private void OnServiceStateChanged()
    {
        // May arrive on the monitor thread — marshal to the UI thread.
        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
            disp.BeginInvoke(SyncStatus);
        else
            SyncStatus();
    }

    private void SyncStatus()
    {
        OnPropertyChanged(nameof(IsTrackingEnabled));

        if (NeedsFirstRun)
            SetStatus("off", "Not started", "Nothing is captured until you press Start recording.");
        else if (!_tracking.IsTrackingEnabled)
            SetStatus("off", "Tracking off", "Keyboard and mouse hooks are removed. Nothing is captured.");
        else if (!_tracking.HooksHealthy)
            SetStatus("error", "Not recording",
                "Windows refused the input hook, so typing is not being counted. Retrying automatically.");
        else if (_tracking.IsExcluded)
            SetStatus("excluded", "Privacy pause",
                string.IsNullOrEmpty(_tracking.ExclusionReason)
                    ? "A protected app is focused — keystrokes are being discarded."
                    : _tracking.ExclusionReason);
        else
            SetStatus("active", "Recording", "Counting keys and mouse input on this PC.");
    }

    private void SetStatus(string kind, string text, string detail)
    {
        StatusText = text;
        StatusDetail = detail;
        StatusKind = kind; // last: listeners read the text when the kind changes
    }

    // ---- Live clock ------------------------------------------------------
    public void StartClock() => _clock.Start();
    public void StopClock() => _clock.Stop();

    /// <summary>While the window is hidden or minimised only the status is polled, slowly.</summary>
    public void SetWindowVisible(bool visible)
    {
        if (_windowVisible == visible) return;
        _windowVisible = visible;
        _clock.Interval = visible ? VisibleInterval : HiddenInterval;

        if (!visible) return;
        SyncStatus();
        CurrentPage.Refresh();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        SyncStatus();
        if (!_windowVisible) return;

        _tickCount++;
        int every = Math.Max(1, CurrentPage.RefreshEveryTicks);
        if (_tickCount % every == 0)
            CurrentPage.Refresh();
    }

    // ---- Inline notification ----------------------------------------------
    private string _toastMessage = string.Empty;
    public string ToastMessage { get => _toastMessage; set => SetProperty(ref _toastMessage, value); }

    private bool _toastIsError;
    public bool ToastIsError { get => _toastIsError; set => SetProperty(ref _toastIsError, value); }

    private string _exportedPath = string.Empty;
    public string ExportedPath { get => _exportedPath; set => SetProperty(ref _exportedPath, value); }

    private void ShowToast(string message, bool isError = false, string exportedPath = "")
    {
        _toastTimer.Stop();
        ToastIsError = isError;
        ExportedPath = exportedPath;
        ToastMessage = message;
        if (!isError) _toastTimer.Start(); // errors stay until dismissed
    }

    private void ShowExport(object? _)
    {
        if (ExportedPath.Length == 0) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{ExportedPath}\""));
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open the folder: {ex.Message}", isError: true);
        }
    }

    // ---- Data management -------------------------------------------------
    private void ClearSession(object? _)
    {
        _tracking.ClearSession();
        CurrentPage.Refresh();
        ShowToast("Session counters reset.");
    }

    private async void ClearAll(object? _)
    {
        bool confirmed = ConfirmDialog.Ask(
            Application.Current.MainWindow,
            "Erase all data?",
            "Lifetime totals, every key count and the full history will be permanently removed. " +
            "This cannot be undone.",
            "Erase everything");
        if (!confirmed) return;

        try
        {
            await _tracking.ClearAllDataAsync();
            ShowToast("All data erased.");
        }
        catch (Exception ex)
        {
            ShowToast($"Could not erase every copy: {ex.Message}", isError: true);
        }
        foreach (var p in Pages) p.Refresh();
        Heatmap.Refresh();
    }

    /// <summary>From the Breakdown page the export matches what is on screen; elsewhere it is all time.</summary>
    private async void ExportCsv(object? parameter)
    {
        var view = parameter as BreakdownViewModel;
        var scope = view?.SelectedScope ?? TrackingService.Scope.AllTime;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export key breakdown",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"KeyStrokes-{scope.ToString().ToLowerInvariant()}-{DateTime.Now:yyyy-MM-dd}.csv",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var stats = view?.GetExportRows() ?? AllTimeRows();
            await ExportService.ExportKeyBreakdownCsvAsync(dlg.FileName, stats);
            ShowToast($"Saved {Path.GetFileName(dlg.FileName)}", exportedPath: dlg.FileName);
        }
        catch (Exception ex)
        {
            ShowToast($"Export failed: {ex.Message}", isError: true);
        }
    }

    private List<KeyStat> AllTimeRows()
    {
        var counts = _tracking.GetCounts(TrackingService.Scope.AllTime);
        long total = counts.Values.Sum();
        return counts.Select(kv => new KeyStat(kv.Key, kv.Value)
        {
            Percentage = total > 0 ? kv.Value * 100.0 / total : 0,
        }).ToList();
    }

    private async void ExportJson(object? _)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export full data",
            Filter = "JSON file (*.json)|*.json",
            FileName = $"KeyStrokes-data-{DateTime.Now:yyyy-MM-dd}.json",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            await ExportService.ExportFullJsonAsync(dlg.FileName, _tracking.GetDataSnapshot());
            ShowToast($"Saved {Path.GetFileName(dlg.FileName)}", exportedPath: dlg.FileName);
        }
        catch (Exception ex)
        {
            ShowToast($"Export failed: {ex.Message}", isError: true);
        }
    }
}
