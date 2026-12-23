using System.Collections.ObjectModel;
using System.Windows.Media;
using KeyStrokes.Helpers;
using KeyStrokes.Models;
using KeyStrokes.Services;

namespace KeyStrokes.ViewModels;

public sealed class HeatmapViewModel : PageViewModel
{
    private readonly Dictionary<int, HeatKey> _byVk = new();

    private long _leftClickCount;
    public long LeftClickCount { get => _leftClickCount; set => SetProperty(ref _leftClickCount, value); }

    private long _rightClickCount;
    public long RightClickCount { get => _rightClickCount; set => SetProperty(ref _rightClickCount, value); }

    private long _middleClickCount;
    public long MiddleClickCount { get => _middleClickCount; set => SetProperty(ref _middleClickCount, value); }

    private long _x1ClickCount;
    public long X1ClickCount { get => _x1ClickCount; set => SetProperty(ref _x1ClickCount, value); }

    private long _x2ClickCount;
    public long X2ClickCount { get => _x2ClickCount; set => SetProperty(ref _x2ClickCount, value); }

    private long _scrollCount;
    public long ScrollCount { get => _scrollCount; set => SetProperty(ref _scrollCount, value); }

    private Brush _leftClickFill = Brushes.Transparent;
    public Brush LeftClickFill { get => _leftClickFill; set => SetProperty(ref _leftClickFill, value); }

    private Brush _rightClickFill = Brushes.Transparent;
    public Brush RightClickFill { get => _rightClickFill; set => SetProperty(ref _rightClickFill, value); }

    private Brush _middleClickFill = Brushes.Transparent;
    public Brush MiddleClickFill { get => _middleClickFill; set => SetProperty(ref _middleClickFill, value); }

    private Brush _x1ClickFill = Brushes.Transparent;
    public Brush X1ClickFill { get => _x1ClickFill; set => SetProperty(ref _x1ClickFill, value); }

    private Brush _x2ClickFill = Brushes.Transparent;
    public Brush X2ClickFill { get => _x2ClickFill; set => SetProperty(ref _x2ClickFill, value); }

    private Brush _scrollFill = Brushes.Transparent;
    public Brush ScrollFill { get => _scrollFill; set => SetProperty(ref _scrollFill, value); }

    private string _mouseTravel = string.Empty;
    public string MouseTravel { get => _mouseTravel; set => SetProperty(ref _mouseTravel, value); }

    private string _mouseTravelTip = string.Empty;
    public string MouseTravelTip { get => _mouseTravelTip; set => SetProperty(ref _mouseTravelTip, value); }

    private string _scrollText = string.Empty;
    public string ScrollText { get => _scrollText; set => SetProperty(ref _scrollText, value); }

    public HeatmapViewModel(TrackingService tracking) : base(tracking)
    {
        var rows = new List<HeatRow>();
        foreach (var rowDef in KeyMapper.KeyboardLayout)
        {
            var keys = new List<HeatKey>();
            foreach (var def in rowDef)
            {
                var key = new HeatKey(def);
                keys.Add(key);
                if (!def.IsSpacer) _byVk[def.Vk] = key;
            }
            rows.Add(new HeatRow(keys));
        }
        Rows = new ObservableCollection<HeatRow>(rows);
    }

    public override string Title => "Heatmap";
    public override string Subtitle => "Where your fingers live.";
    public override string Glyph => "\uE765";
    public override int RefreshEveryTicks => 4; // ~1.25 Hz

    public ObservableCollection<HeatRow> Rows { get; }

    public TrackingService.Scope[] Scopes { get; } =
        { TrackingService.Scope.AllTime, TrackingService.Scope.Today, TrackingService.Scope.Session };

    private TrackingService.Scope _selectedScope = TrackingService.Scope.AllTime;
    public TrackingService.Scope SelectedScope
    {
        get => _selectedScope;
        set { if (SetProperty(ref _selectedScope, value)) Refresh(); }
    }

    private string _hottestKey = "—";
    public string HottestKey { get => _hottestKey; set => SetProperty(ref _hottestKey, value); }

    private long _hottestCount;
    public long HottestCount { get => _hottestCount; set => SetProperty(ref _hottestCount, value); }

    private bool _hasNoData = true;
    public bool HasNoData { get => _hasNoData; set => SetProperty(ref _hasNoData, value); }

    public override void Refresh()
    {
        var counts = Tracking.GetCounts(SelectedScope);
        long Count(int vk) => counts.TryGetValue(vk, out var n) ? n : 0;

        // Keyboard and mouse have separate scales: clicks outnumber any single key
        // many times over and would otherwise leave the whole keyboard cold.
        long keyMax = 0;
        int hottestVk = -1;
        foreach (var kv in counts)
        {
            if (InputCodes.IsKeyboard(kv.Key) && kv.Value > keyMax)
            {
                keyMax = kv.Value;
                hottestVk = kv.Key;
            }
        }
        HottestKey = hottestVk >= 0 ? KeyMapper.FriendlyName(hottestVk) : "—";
        HottestCount = keyMax;

        foreach (var (vk, key) in _byVk)
        {
            long n = Count(vk);
            key.Count = n;
            key.Intensity = Intensity(n, keyMax);
            key.Fill = ColorUtil.HeatBrush(key.Intensity);
        }

        LeftClickCount = Count(0x01);
        RightClickCount = Count(0x02);
        MiddleClickCount = Count(0x04);
        X1ClickCount = Count(0x05);
        X2ClickCount = Count(0x06);
        ScrollCount = Count(0x101) + Count(0x102) + Count(0x103) + Count(0x104);

        long mouseMax = new[]
        {
            LeftClickCount, RightClickCount, MiddleClickCount, X1ClickCount, X2ClickCount, ScrollCount,
        }.Max();

        LeftClickFill = ColorUtil.HeatBrush(Intensity(LeftClickCount, mouseMax));
        RightClickFill = ColorUtil.HeatBrush(Intensity(RightClickCount, mouseMax));
        MiddleClickFill = ColorUtil.HeatBrush(Intensity(MiddleClickCount, mouseMax));
        X1ClickFill = ColorUtil.HeatBrush(Intensity(X1ClickCount, mouseMax));
        X2ClickFill = ColorUtil.HeatBrush(Intensity(X2ClickCount, mouseMax));
        ScrollFill = ColorUtil.HeatBrush(Intensity(ScrollCount, mouseMax));

        double travel = Tracking.GetMouseDistance(SelectedScope);
        MouseTravel = DistanceText.Travel(travel);
        MouseTravelTip = DistanceText.TravelExplanation(travel);
        ScrollText = DistanceText.Scroll(Tracking.GetScrollDistance(SelectedScope));

        HasNoData = keyMax == 0 && mouseMax == 0;
    }

    // A mild gamma so mid-frequency keys still read as warm.
    private static double Intensity(long count, long max)
        => count > 0 && max > 0 ? Math.Pow((double)count / max, 0.55) : 0;
}
