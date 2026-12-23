using System.Collections.ObjectModel;
using KeyStrokes.Helpers;
using KeyStrokes.Models;
using KeyStrokes.Services;

namespace KeyStrokes.ViewModels;

public sealed class DashboardViewModel : PageViewModel
{
    private static readonly int[] MouseButtons = { 0x01, 0x02, 0x04, 0x05, 0x06 };

    private int _refreshes;

    public DashboardViewModel(TrackingService tracking, HeatmapViewModel heatmap) : base(tracking) => Heatmap = heatmap;

    /// <summary>The keyboard heatmap shown in the middle of this page.</summary>
    public HeatmapViewModel Heatmap { get; }

    public override string Title => "Overview";
    public override string Subtitle => "Your typing, live.";
    public override string Glyph => "\uE80F";

    private long _lifetimeTotal;
    public long LifetimeTotal { get => _lifetimeTotal; set => SetProperty(ref _lifetimeTotal, value); }

    private string _sinceText = string.Empty;
    public string SinceText { get => _sinceText; set => SetProperty(ref _sinceText, value); }

    private long _sessionTotal;
    public long SessionTotal { get => _sessionTotal; set => SetProperty(ref _sessionTotal, value); }

    private long _keysToday;
    public long KeysToday { get => _keysToday; set => SetProperty(ref _keysToday, value); }

    private int _kpm;
    public int Kpm { get => _kpm; set => SetProperty(ref _kpm, value); }

    private int _peakKpm;
    public int PeakKpm { get => _peakKpm; set => SetProperty(ref _peakKpm, value); }

    private double _kpmMax = 300;
    public double KpmMax { get => _kpmMax; set => SetProperty(ref _kpmMax, value); }

    private string _sessionDuration = "0m";
    public string SessionDuration { get => _sessionDuration; set => SetProperty(ref _sessionDuration, value); }

    private string _wpm = "0";
    public string Wpm { get => _wpm; set => SetProperty(ref _wpm, value); }

    private long _sessionWords;
    public long SessionWords { get => _sessionWords; set => SetProperty(ref _sessionWords, value); }

    private int _sessionDistinctKeys;
    public int SessionDistinctKeys { get => _sessionDistinctKeys; set => SetProperty(ref _sessionDistinctKeys, value); }

    private long _sessionMouseClicks;
    public long SessionMouseClicks { get => _sessionMouseClicks; set => SetProperty(ref _sessionMouseClicks, value); }

    private string _mouseTravel = string.Empty;
    public string MouseTravel { get => _mouseTravel; set => SetProperty(ref _mouseTravel, value); }

    private string _mouseTravelTip = string.Empty;
    public string MouseTravelTip { get => _mouseTravelTip; set => SetProperty(ref _mouseTravelTip, value); }

    private string _scrollText = string.Empty;
    public string ScrollText { get => _scrollText; set => SetProperty(ref _scrollText, value); }

    private bool _hasNoKeys = true;
    public bool HasNoKeys { get => _hasNoKeys; set => SetProperty(ref _hasNoKeys, value); }

    public ObservableCollection<KeyStat> TopKeys { get; } = new();

    public override void OnActivated()
    {
        _refreshes = 0;
        Refresh();
    }

    public override void Refresh()
    {
        // The heatmap changes slowly, so it is redrawn a quarter as often.
        if (_refreshes++ % 4 == 0) Heatmap.Refresh();

        LifetimeTotal = Tracking.LifetimeTotal;
        SinceText = $"since {Tracking.InstalledUtc.ToLocalTime():d MMMM yyyy}";
        SessionTotal = Tracking.SessionTotal;
        KeysToday = Tracking.KeysToday;

        int kpm = Tracking.GetCurrentKpm();
        Kpm = kpm;
        PeakKpm = Tracking.PeakKpm;
        Wpm = (kpm / 5.0).ToString("0"); // conventional 5 keystrokes ≈ 1 word

        double target = Math.Max(300, Math.Ceiling(Math.Max(kpm, PeakKpm) / 100.0) * 100);
        if (target > KpmMax || target < KpmMax - 100) KpmMax = target;

        var span = DateTime.UtcNow - Tracking.SessionStartUtc;
        SessionDuration = span.TotalHours >= 1
            ? $"{(int)span.TotalHours}h {span.Minutes}m"
            : $"{span.Minutes}m {span.Seconds}s";

        SessionWords = Tracking.SessionKeyPresses / 5;

        var sessionCounts = Tracking.GetCounts(TrackingService.Scope.Session);
        SessionMouseClicks = MouseButtons.Sum(vk => sessionCounts.TryGetValue(vk, out var n) ? n : 0);
        SessionDistinctKeys = sessionCounts.Keys.Count(InputCodes.IsKeyboard);

        double travel = Tracking.SessionMouseDistance;
        MouseTravel = DistanceText.Travel(travel);
        MouseTravelTip = DistanceText.TravelExplanation(travel);
        ScrollText = DistanceText.Scroll(Tracking.SessionScrollDistance);

        RefreshTopKeys();
    }

    private void RefreshTopKeys()
    {
        var keys = Tracking.GetCounts(TrackingService.Scope.AllTime)
            .Where(kv => InputCodes.IsKeyboard(kv.Key))
            .ToList();
        long total = keys.Sum(kv => kv.Value);
        var top = keys.OrderByDescending(kv => kv.Value).Take(5).ToList();

        // Update the small list in place.
        for (int i = 0; i < top.Count; i++)
        {
            long count = top[i].Value;
            double pct = total > 0 ? count * 100.0 / total : 0;
            double frac = top[0].Value > 0 ? (double)count / top[0].Value : 0;

            if (i < TopKeys.Count && TopKeys[i].VkCode == top[i].Key)
            {
                TopKeys[i].Count = count;
                TopKeys[i].Percentage = pct;
                TopKeys[i].BarFraction = frac;
            }
            else
            {
                var stat = new KeyStat(top[i].Key, count) { Percentage = pct, BarFraction = frac };
                if (i < TopKeys.Count) TopKeys[i] = stat;
                else TopKeys.Add(stat);
            }
        }
        while (TopKeys.Count > top.Count) TopKeys.RemoveAt(TopKeys.Count - 1);
        HasNoKeys = TopKeys.Count == 0;
    }
}
