using System.Globalization;
using System.Runtime.InteropServices;

namespace KeyStrokes.Helpers;

/// <summary>
/// Turns recorded pixels and wheel deltas into readable units. Metres are an estimate:
/// they use the physical pixel density the main display reports, so they are marked
/// "≈" and the tooltip says so. If the display reports nothing usable, pixels are shown.
/// </summary>
public static class DistanceText
{
    private const int WheelDeltaPerNotch = 120;

    private static readonly double? PixelsPerInch = QueryPixelsPerInch();

    public static string Travel(double pixels)
    {
        if (PixelsPerInch is not { } ppi) return pixels.ToString("N0", CultureInfo.CurrentCulture) + " px";

        double metres = pixels / ppi * 0.0254;
        if (metres <= 0) return "0 m";
        if (metres < 1) return $"≈ {metres * 100:0} cm";
        if (metres < 100) return $"≈ {metres:0.0} m";
        if (metres < 1000) return $"≈ {metres:0} m";
        return $"≈ {metres / 1000:0.00} km";
    }

    public static string TravelExplanation(double pixels)
    {
        string raw = pixels.ToString("N0", CultureInfo.CurrentCulture) + " px of cursor movement recorded.";
        return PixelsPerInch is { } ppi
            ? $"{raw}\nThe distance on screen is estimated from your main display ({ppi:0} pixels per inch), " +
              "so screens with a different density make it less accurate."
            : raw;
    }

    public static string Scroll(double wheelDelta)
    {
        double notches = Math.Round(wheelDelta / WheelDeltaPerNotch);
        return notches.ToString("N0", CultureInfo.CurrentCulture) + (notches == 1 ? " notch" : " notches");
    }

    private static double? QueryPixelsPerInch()
    {
        const uint MonitorDefaultToPrimary = 1;
        const int RawDpi = 2;
        try
        {
            var monitor = MonitorFromPoint(default, MonitorDefaultToPrimary);
            if (GetDpiForMonitor(monitor, RawDpi, out uint x, out _) == 0 && x is >= 60 and <= 500)
                return x;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(ScreenPoint point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
