using System.Collections.Concurrent;
using System.Threading;
using KeyStrokes.Interop;
using KeyStrokes.Models;

namespace KeyStrokes.Services;

/// <summary>
/// The core engine. Owns the input monitor, the privacy gate, and all counters,
/// and drives persistence. Presses are folded into in-memory counters on the
/// monitor thread under one short lock, which only a clear or a save snapshot also
/// takes; no file or UI work ever happens inside it. The UI polls the current
/// values a few times a second without locking.
/// </summary>
public sealed class TrackingService : IDisposable
{
    private const int KpmWindowMs = 60_000;
    private const int AutosaveIntervalMs = 15_000;

    private readonly Win32InputMonitor _monitor = new();
    private readonly PrivacyService _privacy = new();
    private readonly StorageService _storage = new();

    private readonly ConcurrentDictionary<int, long> _lifetime = new();
    private readonly ConcurrentDictionary<int, long> _session = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, long>> _daily = new();

    private double _lifetimeMouseDistance;
    private double _lifetimeScrollDistance;
    private double _sessionMouseDistance;
    private double _sessionScrollDistance;
    private readonly ConcurrentDictionary<string, double> _dailyMouseDistance = new();
    private readonly ConcurrentDictionary<string, double> _dailyScrollDistance = new();

    // Guards every counter update, the KPM queue, clears and save snapshots.
    private readonly object _dataLock = new();
    private readonly Queue<long> _kpmTimestamps = new();

    private long _lifetimeTotal;
    private long _sessionTotal;
    private int _peakKpm;

    private AppSettings _settings = new();
    private DateTime _installedUtc = DateTime.UtcNow;
    private DateTime _sessionStartUtc = DateTime.UtcNow;

    private volatile bool _enabled;
    private volatile bool _dirty;
    private Timer? _autosaveTimer;
    private int _autosaveRunning;
    private bool _initialized;

    /// <summary>Raised (possibly off the UI thread) when capture/privacy state changes.</summary>
    public event Action? StateChanged;

    // ---- Public state (read by view models) ------------------------------
    public PrivacyService Privacy => _privacy;
    public StorageService Storage => _storage;
    public AppSettings Settings => _settings;

    public bool IsTrackingEnabled => _enabled;

    /// <summary>
    /// False when tracking is on but Windows refused a hook, so input is not (fully) being
    /// counted. Changes raise <see cref="StateChanged"/>; installation is retried automatically.
    /// </summary>
    public bool HooksHealthy => !_enabled || _monitor.HooksHealthy;

    public bool IsExcluded => _privacy.IsCurrentlyExcluded;
    public string ExclusionReason => _privacy.CurrentReason;
    public bool IsActivelyCapturing => _enabled && !_privacy.IsCurrentlyExcluded;

    public long LifetimeTotal => Interlocked.Read(ref _lifetimeTotal);
    public long SessionTotal => Interlocked.Read(ref _sessionTotal);

    /// <summary>Keyboard presses this session (no mouse buttons or wheel).</summary>
    public long SessionKeyPresses => SessionTotal;

    public int PeakKpm => _peakKpm;
    public DateTime SessionStartUtc => _sessionStartUtc;
    public DateTime InstalledUtc => _installedUtc;

    public double SessionMouseDistance => _sessionMouseDistance;
    public double SessionScrollDistance => _sessionScrollDistance;
    public double LifetimeMouseDistance => _lifetimeMouseDistance;
    public double LifetimeScrollDistance => _lifetimeScrollDistance;

    public double GetMouseDistance(Scope scope) => scope switch
    {
        Scope.Session => _sessionMouseDistance,
        Scope.Today => _dailyMouseDistance.TryGetValue(TodayKey, out var d) ? d : 0,
        _ => _lifetimeMouseDistance,
    };

    public double GetScrollDistance(Scope scope) => scope switch
    {
        Scope.Session => _sessionScrollDistance,
        Scope.Today => _dailyScrollDistance.TryGetValue(TodayKey, out var d) ? d : 0,
        _ => _lifetimeScrollDistance,
    };

    public long KeysToday
    {
        get
        {
            return _daily.TryGetValue(TodayKey, out var day) ? InputCodes.SumKeyboard(day) : 0;
        }
    }

    private static string TodayKey => DayKey.Today;

    // ---- Lifecycle -------------------------------------------------------
    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        var data = _storage.Load();
        _installedUtc = data.InstalledUtc;
        _settings = data.Settings;

        foreach (var kv in data.LifetimeKeyCounts)
        {
            _lifetime[kv.Key] = kv.Value;
        }
        // Older files counted mouse input here too, so derive the total from the codes.
        _lifetimeTotal = InputCodes.SumKeyboard(data.LifetimeKeyCounts);
        foreach (var day in data.DailyKeyCounts)
        {
            var bucket = new ConcurrentDictionary<int, long>();
            foreach (var kv in day.Value) bucket[kv.Key] = kv.Value;
            _daily[day.Key] = bucket;
        }

        _lifetimeMouseDistance = data.LifetimeMouseDistance;
        _lifetimeScrollDistance = data.LifetimeScrollDistance;
        foreach (var kv in data.DailyMouseDistance) _dailyMouseDistance[kv.Key] = kv.Value;
        foreach (var kv in data.DailyScrollDistance) _dailyScrollDistance[kv.Key] = kv.Value;

        _privacy.UpdateRules(_settings);
        _privacy.ExclusionChanged += () => StateChanged?.Invoke();

        _monitor.KeyDown += OnKeyDown;
        _monitor.MouseMoved += OnMouseMoved;
        _monitor.MouseScrolled += OnMouseScrolled;
        _monitor.ForegroundChanged += info => _privacy.Evaluate(info);
        _monitor.HealthChanged += () => StateChanged?.Invoke();

        // Always save once: replaces an older version's backup and persists repaired dates.
        _dirty = true;
        _autosaveTimer = new Timer(_ => AutosaveTick(), null, AutosaveIntervalMs, AutosaveIntervalMs);

        _monitor.CountInjectedInput = _settings.CountInjectedInput;
        SetTrackingEnabled(_settings.TrackingEnabled, persist: false);
    }

    /// <summary>Whether input generated by other programs is counted; persisted.</summary>
    public void SetCountInjectedInput(bool count)
    {
        _settings.CountInjectedInput = count;
        _monitor.CountInjectedInput = count;
        _ = SaveNowAsync();
    }

    public void SetTrackingEnabled(bool enabled, bool persist = true)
    {
        if (enabled)
        {
            _monitor.CaptureEnabled = true;
            _monitor.Start();          // installs WH_KEYBOARD_LL
        }
        else
        {
            _monitor.CaptureEnabled = false;
            _monitor.Stop();           // fully unhooks — zero CPU, absolute privacy
        }

        _enabled = enabled;
        _settings.TrackingEnabled = enabled;

        if (persist)
        {
            _dirty = true;
            _ = SaveNowAsync();
        }
        StateChanged?.Invoke();
    }

    // ---- Hot path (monitor thread) ---------------------------------------
    private void OnMouseMoved(double distance)
    {
        if (_privacy.IsCurrentlyExcluded) return;

        string today = TodayKey;
        lock (_dataLock)
        {
            _lifetimeMouseDistance += distance;
            _sessionMouseDistance += distance;
            _dailyMouseDistance[today] = _dailyMouseDistance.GetValueOrDefault(today) + distance;
            _dirty = true;
        }
    }

    private void OnMouseScrolled(double distance)
    {
        if (_privacy.IsCurrentlyExcluded) return;

        string today = TodayKey;
        lock (_dataLock)
        {
            _lifetimeScrollDistance += distance;
            _sessionScrollDistance += distance;
            _dailyScrollDistance[today] = _dailyScrollDistance.GetValueOrDefault(today) + distance;
            _dirty = true;
        }
    }

    private void OnKeyDown(int vk)
    {
        // Second guard: even though the monitor is live, drop the press if the
        // focused app is on the privacy exclusion list.
        if (_privacy.IsCurrentlyExcluded) return;

        string today = TodayKey;
        lock (_dataLock)
        {
            _lifetime.AddOrUpdate(vk, 1, static (_, v) => v + 1);
            _session.AddOrUpdate(vk, 1, static (_, v) => v + 1);

            var bucket = _daily.GetOrAdd(today, static _ => new ConcurrentDictionary<int, long>());
            bucket.AddOrUpdate(vk, 1, static (_, v) => v + 1);

            // Mouse buttons and wheel keep their per-code counts above, but they are
            // not keystrokes: no totals, no KPM.
            if (InputCodes.IsKeyboard(vk))
            {
                Interlocked.Increment(ref _lifetimeTotal);
                Interlocked.Increment(ref _sessionTotal);

                _kpmTimestamps.Enqueue(Environment.TickCount64);
                int kpm = CountRecentPresses();
                if (kpm > _peakKpm) _peakKpm = kpm;
            }

            _dirty = true;
        }
    }

    // ---- KPM -------------------------------------------------------------
    public int GetCurrentKpm()
    {
        lock (_dataLock) return CountRecentPresses();
    }

    /// <summary>Drops presses older than the window. Call with <see cref="_dataLock"/> held.</summary>
    private int CountRecentPresses()
    {
        long cutoff = Environment.TickCount64 - KpmWindowMs;
        while (_kpmTimestamps.Count > 0 && _kpmTimestamps.Peek() < cutoff)
            _kpmTimestamps.Dequeue();
        return _kpmTimestamps.Count;
    }

    // ---- Snapshots for the views -----------------------------------------
    public enum Scope { AllTime, Today, Session }

    public IReadOnlyDictionary<int, long> GetCounts(Scope scope) => scope switch
    {
        Scope.Session => new Dictionary<int, long>(_session),
        Scope.Today => _daily.TryGetValue(TodayKey, out var d)
            ? new Dictionary<int, long>(d)
            : new Dictionary<int, long>(),
        _ => new Dictionary<int, long>(_lifetime),
    };

    /// <summary>Ordered (oldest→newest) keyboard totals for each day that has any.</summary>
    public IReadOnlyList<(DateTime Date, long Total)> GetDailyTotals()
    {
        var list = new List<(DateTime, long)>();
        foreach (var kv in _daily)
        {
            if (!DayKey.TryParse(kv.Key, out var date)) continue;
            long sum = InputCodes.SumKeyboard(kv.Value);
            if (sum > 0) list.Add((date, sum));
        }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
    }

    // ---- Session / data management ---------------------------------------
    public void ClearSession()
    {
        lock (_dataLock) ResetSession();
        StateChanged?.Invoke();
    }

    /// <summary>Call with <see cref="_dataLock"/> held.</summary>
    private void ResetSession()
    {
        _session.Clear();
        Interlocked.Exchange(ref _sessionTotal, 0);
        _sessionMouseDistance = 0;
        _sessionScrollDistance = 0;
        _peakKpm = 0;
        _sessionStartUtc = DateTime.UtcNow;
        _kpmTimestamps.Clear();
    }

    /// <summary>
    /// Erases all counts in memory and every copy on disk, including the backup.
    /// Throws if a file could not be erased; the next save tries again.
    /// </summary>
    public async Task ClearAllDataAsync()
    {
        lock (_dataLock)
        {
            ResetSession();
            _lifetime.Clear();
            _daily.Clear();
            _dailyMouseDistance.Clear();
            _dailyScrollDistance.Clear();
            _lifetimeMouseDistance = 0;
            _lifetimeScrollDistance = 0;
            Interlocked.Exchange(ref _lifetimeTotal, 0);
            _installedUtc = DateTime.UtcNow;
        }

        try
        {
            await Task.Run(() => _storage.Erase(TakeSnapshotForSave));
        }
        catch
        {
            _dirty = true;
            throw;
        }
        finally
        {
            StateChanged?.Invoke();
        }
    }

    public void UpdatePrivacyRules(AppSettings settings)
    {
        _settings.ExcludedProcesses = settings.ExcludedProcesses;
        _settings.ExcludedTitleKeywords = settings.ExcludedTitleKeywords;
        _privacy.UpdateRules(_settings);
        _dirty = true;
    }

    /// <summary>A consistent copy of all data, for export.</summary>
    public AppData GetDataSnapshot() => BuildSnapshot();

    // ---- Persistence -----------------------------------------------------
    private AppData BuildSnapshot()
    {
        lock (_dataLock)
        {
            var data = new AppData
            {
                InstalledUtc = _installedUtc,
                Settings = _settings,
                LifetimeKeyCounts = new Dictionary<int, long>(_lifetime),
                LifetimeMouseDistance = _lifetimeMouseDistance,
                LifetimeScrollDistance = _lifetimeScrollDistance,
                DailyMouseDistance = new Dictionary<string, double>(_dailyMouseDistance),
                DailyScrollDistance = new Dictionary<string, double>(_dailyScrollDistance),
            };
            foreach (var day in _daily)
                data.DailyKeyCounts[day.Key] = new Dictionary<int, long>(day.Value);
            return data;
        }
    }

    private AppData TakeSnapshotForSave()
    {
        _dirty = false; // before copying, so a press during the save marks it dirty again
        return BuildSnapshot();
    }

    private void AutosaveTick()
    {
        // Skip if the previous autosave is still waiting on a slow disk.
        if (!_dirty || Interlocked.Exchange(ref _autosaveRunning, 1) == 1) return;
        try { SaveNow(); }
        finally { Interlocked.Exchange(ref _autosaveRunning, 0); }
    }

    /// <summary>Saves synchronously. Returns false (and retries at the next autosave) on failure.</summary>
    private bool SaveNow()
    {
        try
        {
            _storage.Save(TakeSnapshotForSave);
            return true;
        }
        catch
        {
            _dirty = true;
            return false;
        }
    }

    /// <summary>Saves off the calling thread. The result is false if the write failed.</summary>
    public Task<bool> SaveNowAsync() => Task.Run(SaveNow);

    /// <summary>
    /// Stops capture and commits the data, waiting at most <paramref name="saveTimeout"/>
    /// for the disk. Safe to call on the UI thread: the save never needs that thread.
    /// </summary>
    public bool Shutdown(TimeSpan saveTimeout)
    {
        _autosaveTimer?.Dispose();
        _autosaveTimer = null;
        _monitor.CaptureEnabled = false;

        // Save before unhooking: at logoff Windows allows only a few seconds.
        var save = SaveNowAsync();
        bool saved = save.Wait(saveTimeout) && save.Result;
        _monitor.Stop();
        return saved;
    }

    public void Dispose()
    {
        _autosaveTimer?.Dispose();
        _monitor.Dispose();
    }
}
