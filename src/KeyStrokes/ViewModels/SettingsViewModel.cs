using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using KeyStrokes.Helpers;
using KeyStrokes.Models;
using KeyStrokes.Services;

namespace KeyStrokes.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(TrackingService tracking) : base(tracking)
    {
        _excludedProcessesText = string.Join(Environment.NewLine, tracking.Settings.ExcludedProcesses);
        _excludedTitleKeywordsText = string.Join(Environment.NewLine, tracking.Settings.ExcludedTitleKeywords);
        _savedProcessesText = _excludedProcessesText;
        _savedTitleKeywordsText = _excludedTitleKeywordsText;
        _minimizeToTray = tracking.Settings.MinimizeToTrayOnClose;

        SaveCommand = new RelayCommand(SavePrivacy);
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
    }

    public override string Title => "Settings";
    public override string Subtitle => "Privacy, exclusions & data.";
    public override string Glyph => "\uE713";
    public override int RefreshEveryTicks => int.MaxValue; // static page — never auto-polls

    public ICommand SaveCommand { get; }
    public ICommand OpenDataFolderCommand { get; }

    public string DataFolderPath => Tracking.Storage.DataDirectory;
    public string DataFilePath => Tracking.Storage.DataFilePath;

    private string _excludedProcessesText;
    public string ExcludedProcessesText
    {
        get => _excludedProcessesText;
        set { if (SetProperty(ref _excludedProcessesText, value)) OnRulesEdited(); }
    }

    private string _excludedTitleKeywordsText;
    public string ExcludedTitleKeywordsText
    {
        get => _excludedTitleKeywordsText;
        set { if (SetProperty(ref _excludedTitleKeywordsText, value)) OnRulesEdited(); }
    }

    private string _savedProcessesText;
    private string _savedTitleKeywordsText;

    public bool HasUnsavedChanges =>
        !SplitLines(ExcludedProcessesText).SequenceEqual(SplitLines(_savedProcessesText)) ||
        !SplitLines(ExcludedTitleKeywordsText).SequenceEqual(SplitLines(_savedTitleKeywordsText));

    private void OnRulesEdited()
    {
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>Apps with a window right now, offered by the "add a running app" picker.</summary>
    public ObservableCollection<string> RunningApps { get; } = new();

    public void LoadRunningApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero)
                        names.Add(process.ProcessName);
                }
                catch (InvalidOperationException) { /* exited while being listed */ }
            }
        }

        RunningApps.Clear();
        foreach (var name in names) RunningApps.Add(name);
    }

    public void AddProtectedApp(string name)
    {
        var lines = SplitLines(ExcludedProcessesText);
        if (!lines.Contains(name, StringComparer.OrdinalIgnoreCase)) lines.Add(name);
        ExcludedProcessesText = string.Join(Environment.NewLine, lines);
    }

    public bool CountInjectedInput
    {
        get => Tracking.Settings.CountInjectedInput;
        set
        {
            if (value == Tracking.Settings.CountInjectedInput) return;
            Tracking.SetCountInjectedInput(value);
            OnPropertyChanged();
        }
    }

    private bool _minimizeToTray;
    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTray;
        set
        {
            if (SetProperty(ref _minimizeToTray, value))
            {
                Tracking.Settings.MinimizeToTrayOnClose = value;
                _ = Tracking.SaveNowAsync();
            }
        }
    }

    private string _statusMessage = string.Empty;
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    private bool _saveFailed;
    public bool SaveFailed { get => _saveFailed; set => SetProperty(ref _saveFailed, value); }

    private async void SavePrivacy(object? _)
    {
        var settings = new AppSettings
        {
            ExcludedProcesses = SplitLines(ExcludedProcessesText)
                .Select(PrivacyService.NormalizeProcessRule)
                .Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            ExcludedTitleKeywords = SplitLines(ExcludedTitleKeywordsText)
                .Where(k => PrivacyService.NormalizeTitle(k).Length > 0)
                .ToList(),
        };
        // Show what was actually saved, e.g. "KeePass" for "C:\Apps\KeePass.exe".
        ExcludedProcessesText = string.Join(Environment.NewLine, settings.ExcludedProcesses);
        ExcludedTitleKeywordsText = string.Join(Environment.NewLine, settings.ExcludedTitleKeywords);
        Tracking.UpdatePrivacyRules(settings);
        _savedProcessesText = ExcludedProcessesText;
        _savedTitleKeywordsText = ExcludedTitleKeywordsText;
        OnPropertyChanged(nameof(HasUnsavedChanges));

        bool saved = await Tracking.SaveNowAsync();
        SaveFailed = !saved;
        StatusMessage = saved
            ? $"Saved — {settings.ExcludedProcesses.Count} apps, {settings.ExcludedTitleKeywords.Count} keywords protected."
            : "Rules are active, but could not be written to disk yet. KeyStrokes will retry.";
    }

    private void OpenDataFolder(object? _)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Tracking.Storage.DataDirectory,
                UseShellExecute = true,
            });
        }
        catch { /* folder may not exist yet; ignore */ }
    }

    private static List<string> SplitLines(string text) => text
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(s => s.Trim())
        .Where(s => s.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}
