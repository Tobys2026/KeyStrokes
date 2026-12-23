using System.Globalization;
using System.IO;
using System.Text.Json;
using KeyStrokes.Models;

namespace KeyStrokes.Services;

/// <summary>
/// Local-only persistence. Reads/writes a single JSON document under
/// %APPDATA%\KeyStrokes. Each file is written to a temp file, flushed to disk and
/// then swapped in, so an interrupted write leaves the previous version intact.
///
/// data.json.bak holds the state as of the end of the previous day, not the previous
/// save. Comparing two saves taken seconds apart would reveal the keys pressed in
/// between; comparing data.json with this backup only yields today's totals, which
/// data.json already contains.
/// There is no network path anywhere in this class.
/// </summary>
public sealed class StorageService
{
    private const int ReadAttempts = 10;
    private const int ReadRetryDelayMs = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _dir;
    private readonly string _file;
    private readonly string _tmp;
    private readonly string _bak;
    private readonly object _ioLock = new();

    // Identifies what the current .bak was built from; null forces a rewrite.
    private string? _backupKey;
    private bool _purgePending;

    public string DataDirectory => _dir;
    public string DataFilePath => _file;

    /// <summary>Set by <see cref="Load"/> when damaged data was found; null otherwise.</summary>
    public string? LoadWarning { get; private set; }

    public StorageService()
    {
        _dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "KeyStrokes");
        _file = Path.Combine(_dir, "data.json");
        _tmp = _file + ".tmp";
        _bak = _file + ".bak";
    }

    /// <summary>
    /// Loads the data, falling back to the backup when the main file is missing or
    /// damaged. Throws if a file exists but cannot be read (for example, locked):
    /// starting empty in that case would overwrite good data at the next save.
    /// </summary>
    public AppData Load()
    {
        lock (_ioLock)
        {
            LoadWarning = null;
            Directory.CreateDirectory(_dir);

            var data = TryRead(_file, out bool primaryDamaged);
            if (data == null)
            {
                data = TryRead(_bak, out bool backupDamaged);

                if (primaryDamaged) Quarantine(_file);
                if (backupDamaged) Quarantine(_bak);

                if (primaryDamaged || backupDamaged)
                {
                    LoadWarning = data != null
                        ? "The data file was damaged, so your statistics were restored from the last daily backup. " +
                          "Counts recorded since that backup are missing."
                        : "The data file was damaged and no usable backup was found, so statistics start from zero.";
                    LoadWarning += $"\n\nThe damaged file was kept in:\n{_dir}";
                }
            }

            return data ?? new AppData();
        }
    }

    /// <summary>Returns null when the file is missing or damaged; throws when it is unreadable.</summary>
    private static AppData? TryRead(string path, out bool damaged)
    {
        damaged = false;
        if (!File.Exists(path)) return null;

        string json = ReadWithRetry(path);
        try
        {
            var data = JsonSerializer.Deserialize<AppData>(json, JsonOptions);
            if (data != null) return Normalize(data);
        }
        catch (JsonException) { }

        damaged = true;
        return null;
    }

    private static string ReadWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Antivirus and backup tools can hold the file briefly.
                if (attempt >= ReadAttempts)
                    throw new IOException($"Could not read {path}. Another program may be using it.\n\n{ex.Message}", ex);
                Thread.Sleep(ReadRetryDelayMs);
            }
        }
    }

    private static void Quarantine(string path)
    {
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        File.Move(path, $"{path}.corrupt-{stamp}", overwrite: true);
    }

    private static AppData Normalize(AppData data)
    {
        data.LifetimeKeyCounts ??= new();
        data.DailyKeyCounts ??= new();
        data.DailyMouseDistance ??= new();
        data.DailyScrollDistance ??= new();
        data.Settings ??= new AppSettings();
        data.Settings.ExcludedProcesses ??= new();
        data.Settings.ExcludedTitleKeywords ??= new();

        // Rebuild the per-day maps: drops null days and repairs dates that older
        // versions wrote in the regional calendar.
        var keys = new Dictionary<string, Dictionary<int, long>>();
        foreach (var (rawDay, counts) in data.DailyKeyCounts)
        {
            if (counts == null) continue;
            string day = DayKey.Repair(rawDay, data.InstalledUtc);
            if (!keys.TryGetValue(day, out var bucket)) keys[day] = bucket = new();
            foreach (var (vk, n) in counts)
                bucket[vk] = bucket.GetValueOrDefault(vk) + n;
        }
        data.DailyKeyCounts = keys;
        data.DailyMouseDistance = RepairDays(data.DailyMouseDistance, data.InstalledUtc);
        data.DailyScrollDistance = RepairDays(data.DailyScrollDistance, data.InstalledUtc);
        return data;
    }

    private static Dictionary<string, double> RepairDays(Dictionary<string, double> source, DateTime installedUtc)
    {
        var result = new Dictionary<string, double>();
        foreach (var (rawDay, value) in source)
        {
            string day = DayKey.Repair(rawDay, installedUtc);
            result[day] = result.GetValueOrDefault(day) + value;
        }
        return result;
    }

    /// <summary>
    /// Writes the data synchronously. The snapshot is taken once this call owns the
    /// files, so an older snapshot can never be written after a newer one.
    /// </summary>
    public void Save(Func<AppData> snapshot)
    {
        lock (_ioLock)
        {
            Directory.CreateDirectory(_dir);
            var data = snapshot();
            WriteDurable(_file, data);

            if (_purgePending) PurgeOldCopies(); // an earlier erase could not finish

            try { UpdateBackup(data); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The live file is safe; the backup is retried on the next save.
            }
        }
    }

    /// <summary>
    /// Replaces the live file with the (already cleared) snapshot and deletes every
    /// other copy. Throws if anything could not be removed; the next save retries.
    /// </summary>
    public void Erase(Func<AppData> clearedSnapshot)
    {
        lock (_ioLock)
        {
            _purgePending = true;
            Directory.CreateDirectory(_dir);
            WriteDurable(_file, clearedSnapshot());
            PurgeOldCopies();
        }
    }

    private void PurgeOldCopies()
    {
        _backupKey = null;
        File.Delete(_bak);
        File.Delete(_tmp);
        foreach (var old in Directory.GetFiles(_dir, "data.json*.corrupt-*"))
            File.Delete(old);
        _purgePending = false;
    }

    private void UpdateBackup(AppData data)
    {
        string today = DayKey.Today;
        string key = today + JsonSerializer.Serialize(data.Settings, JsonOptions);
        if (key == _backupKey) return;

        WriteDurable(_bak, WithoutToday(data, today));
        _backupKey = key;
    }

    /// <summary>The same data with everything recorded today subtracted.</summary>
    private static AppData WithoutToday(AppData data, string today)
    {
        var result = new AppData
        {
            SchemaVersion = data.SchemaVersion,
            InstalledUtc = data.InstalledUtc,
            Settings = data.Settings,
            LifetimeKeyCounts = new Dictionary<int, long>(data.LifetimeKeyCounts),
            LifetimeMouseDistance = data.LifetimeMouseDistance,
            LifetimeScrollDistance = data.LifetimeScrollDistance,
        };

        foreach (var (day, counts) in data.DailyKeyCounts)
        {
            if (day != today)
            {
                result.DailyKeyCounts[day] = counts;
                continue;
            }
            foreach (var (vk, n) in counts)
            {
                long left = result.LifetimeKeyCounts.GetValueOrDefault(vk) - n;
                if (left > 0) result.LifetimeKeyCounts[vk] = left;
                else result.LifetimeKeyCounts.Remove(vk);
            }
        }
        foreach (var (day, distance) in data.DailyMouseDistance)
        {
            if (day != today) result.DailyMouseDistance[day] = distance;
            else result.LifetimeMouseDistance = Math.Max(0, result.LifetimeMouseDistance - distance);
        }
        foreach (var (day, distance) in data.DailyScrollDistance)
        {
            if (day != today) result.DailyScrollDistance[day] = distance;
            else result.LifetimeScrollDistance = Math.Max(0, result.LifetimeScrollDistance - distance);
        }
        return result;
    }

    private void WriteDurable(string path, AppData data)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions);
        using (var stream = new FileStream(_tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(json);
            stream.Flush(flushToDisk: true); // on disk before the swap, so a power cut cannot leave an empty file
        }
        File.Move(_tmp, path, overwrite: true);
    }
}
