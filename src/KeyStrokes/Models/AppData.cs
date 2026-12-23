using System.Globalization;
using System.Text.Json.Serialization;

namespace KeyStrokes.Models;

/// <summary>
/// The complete on-disk state. Stored as a single JSON document. Note that this
/// only ever holds *aggregate counts* — per-key totals and per-day totals. The
/// order keys were pressed in is never recorded, so typed content (passwords,
/// messages, etc.) is not reconstructable from this file by design.
/// </summary>
public sealed class AppData : IJsonOnDeserialized
{
    // Runs only for data read from disk, never for a freshly created document.
    void IJsonOnDeserialized.OnDeserialized() => (Settings ??= new()).TreatAsStartedIfUnrecorded();

    public int SchemaVersion { get; set; } = 1;

    public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Lifetime total presses per virtual-key code.</summary>
    public Dictionary<int, long> LifetimeKeyCounts { get; set; } = new();

    /// <summary>Per-day totals, keyed by "yyyy-MM-dd" then by virtual-key code.</summary>
    public Dictionary<string, Dictionary<int, long>> DailyKeyCounts { get; set; } = new();

    public double LifetimeMouseDistance { get; set; }
    public double LifetimeScrollDistance { get; set; }

    public Dictionary<string, double> DailyMouseDistance { get; set; } = new();
    public Dictionary<string, double> DailyScrollDistance { get; set; } = new();

    public AppSettings Settings { get; set; } = new();

    /// <summary>Lifetime keyboard presses; mouse buttons and wheel are not included.</summary>
    [JsonIgnore]
    public long LifetimeTotal
    {
        get
        {
            return InputCodes.SumKeyboard(LifetimeKeyCounts);
        }
    }
}

/// <summary>Separates keyboard presses from the mouse codes stored in the same maps.</summary>
public static class InputCodes
{
    /// <summary>False for mouse buttons (0x01, 0x02, 0x04-0x06) and the wheel pseudo-codes (0x100 and up).</summary>
    public static bool IsKeyboard(int vk) =>
        vk is > 0 and < 0x100 and not (0x01 or 0x02 or 0x04 or 0x05 or 0x06);

    public static long SumKeyboard(IEnumerable<KeyValuePair<int, long>> counts)
    {
        long sum = 0;
        foreach (var kv in counts)
            if (IsKeyboard(kv.Key)) sum += kv.Value;
        return sum;
    }
}

/// <summary>The "yyyy-MM-dd" keys of the per-day maps: always local date, Gregorian calendar.</summary>
public static class DayKey
{
    private const string Format = "yyyy-MM-dd";

    public static string Today => From(DateTime.Now);

    public static string From(DateTime date) => date.ToString(Format, CultureInfo.InvariantCulture);

    public static bool TryParse(string key, out DateTime date) =>
        DateTime.TryParseExact(key, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
        && IsPlausibleYear(date.Year);

    /// <summary>
    /// Older versions wrote the date in the Windows region's calendar (2569-12-22 or
    /// 1448-07-13 for 2026-12-22). Converts such a key when the result falls between
    /// installation and now; any other key is returned unchanged.
    /// </summary>
    public static string Repair(string key, DateTime installedUtc)
    {
        var parts = key.Split('-');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int year)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int month)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int day)
            || IsPlausibleYear(year))
            return key;

        Calendar[] calendars = { new ThaiBuddhistCalendar(), new UmAlQuraCalendar(), new PersianCalendar(), new HijriCalendar() };
        foreach (var calendar in calendars)
        {
            try
            {
                var date = calendar.ToDateTime(year, month, day, 0, 0, 0, 0);
                if ((date - installedUtc).TotalDays >= -2 && (date - DateTime.UtcNow).TotalDays <= 2)
                    return From(date);
            }
            catch (ArgumentOutOfRangeException) { /* not a date in this calendar */ }
        }
        return key;
    }

    private static bool IsPlausibleYear(int year) => year is >= 2000 and < 2400;
}

public sealed class AppSettings
{
    private bool? _hasStarted;
    private bool? _trackingEnabled;

    /// <summary>
    /// False only on a fresh install until "Start recording" is pressed. Always written
    /// to disk, so quitting before pressing Start does not count as having started.
    /// </summary>
    public bool HasStarted { get => _hasStarted ?? false; set => _hasStarted = value; }

    /// <summary>A data file that predates the flag belongs to someone already recording.</summary>
    internal void TreatAsStartedIfUnrecorded() => _hasStarted ??= true;

    /// <summary>Whether capture is armed. The user's master toggle persists here.</summary>
    public bool TrackingEnabled { get => _trackingEnabled ?? HasStarted; set => _trackingEnabled = value; }

    /// <summary>Count input generated by other programs (macros, remote control), not just real devices.</summary>
    public bool CountInjectedInput { get; set; }

    /// <summary>Minimize to the system tray instead of exiting when the window closes.</summary>
    public bool MinimizeToTrayOnClose { get; set; } = true;

    /// <summary>Process names (without extension, case-insensitive) that pause capture.</summary>
    public List<string> ExcludedProcesses { get; set; } = new()
    {
        "keepass", "keepassxc", "1password", "1passwordexe", "bitwarden",
        "lastpass", "dashlane", "nordpass", "protonpass", "enpass", "keeper",
    };

    /// <summary>Foreground window-title keywords (case-insensitive) that pause capture.</summary>
    public List<string> ExcludedTitleKeywords { get; set; } = new()
    {
        "password", "sign in", "signin", "log in", "login", "authentic",
        "unlock", "credential", "passphrase",
    };
}
