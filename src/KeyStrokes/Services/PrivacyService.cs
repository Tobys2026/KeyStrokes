using System.Text;
using KeyStrokes.Interop;
using KeyStrokes.Models;

namespace KeyStrokes.Services;

/// <summary>
/// Decides whether capture should be suspended for the currently focused window.
/// When a password manager, or a window whose title looks like a sign-in page, is in
/// the foreground, keystrokes are discarded at the source and never counted or stored.
/// It works from process names and window titles only: a password field inside a
/// window that matches no rule is not detected.
/// </summary>
public sealed class PrivacyService
{
    // Always applied on top of the user's lists, which replace the defaults once saved
    // and so would never pick up additions made here.
    private static readonly string[] BuiltInProcesses =
    {
        "credentialuibroker", // the "Windows Security" credential / PIN prompt
        "logonui", "lockapp",
    };

    // Matched only at the start of a word, so "log on" does not match "blog on".
    private static readonly string[] BuiltInTitleKeywords =
    {
        "log on", "logon", "passcode", "verification code", "two factor", "2 step verification",
    };

    private volatile string[] _processes = Array.Empty<string>();
    private volatile string[] _titleKeywords = Array.Empty<string>();

    private volatile bool _currentlyExcluded;
    private volatile string _currentReason = string.Empty;

    /// <summary>True when the focused app matches an exclusion rule.</summary>
    public bool IsCurrentlyExcluded => _currentlyExcluded;

    /// <summary>Human-readable description of why capture is paused (for the UI).</summary>
    public string CurrentReason => _currentReason;

    public event Action? ExclusionChanged;

    public void UpdateRules(AppSettings settings)
    {
        _processes = settings.ExcludedProcesses
            .Select(p => NormalizeProcessRule(p).ToLowerInvariant())
            .Where(p => p.Length > 0)
            .ToArray();

        _titleKeywords = settings.ExcludedTitleKeywords
            .Select(NormalizeTitle)
            .Where(p => p.Length > 0)
            .ToArray();
    }

    /// <summary>
    /// Reduces what people naturally enter — "App.exe", a quoted or full path — to the
    /// bare process name that rules are compared with. Empty when nothing usable is left.
    /// </summary>
    public static string NormalizeProcessRule(string? rule)
    {
        string name = (rule ?? string.Empty).Trim().Trim('"').Trim();
        name = name[(name.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.Trim();
    }

    /// <summary>
    /// Lower-cases and turns every run of spaces, hyphens and underscores into one space,
    /// so "Sign-in", "sign in" and "SIGN\u00A0IN" all compare equal.
    /// </summary>
    public static string NormalizeTitle(string? text)
    {
        var sb = new StringBuilder();
        foreach (char c in text ?? string.Empty)
        {
            // U+2010 to U+2015 are the typographic hyphens and dashes.
            bool separator = char.IsWhiteSpace(c) || c is '-' or '_' or (>= '\u2010' and <= '\u2015');
            if (!separator) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().TrimEnd();
    }

    private static bool ContainsAtWordStart(string text, string keyword)
    {
        for (int i = text.IndexOf(keyword, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(keyword, i + 1, StringComparison.Ordinal))
        {
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
        }
        return false;
    }

    /// <summary>Re-evaluate against the focused window. Called from the monitor thread whenever
    /// focus or the focused window's title changes, and every couple of seconds.</summary>
    public void Evaluate(ForegroundInfo info)
    {
        bool excluded = false;
        string reason = string.Empty;

        string proc = info.ProcessName?.ToLowerInvariant() ?? string.Empty;
        if (proc.Length == 0)
        {
            // Can't tell what this is, so don't count what is typed into it.
            excluded = true;
            reason = "Paused — the focused app could not be identified";
        }
        else if (Array.IndexOf(BuiltInProcesses, proc) >= 0 || Array.Exists(_processes, rule => proc.Contains(rule)))
        {
            excluded = true;
            reason = $"Paused — {info.ProcessName} is a protected app";
        }

        if (!excluded && !string.IsNullOrEmpty(info.Title))
        {
            string title = NormalizeTitle(info.Title);
            if (Array.Exists(_titleKeywords, kw => title.Contains(kw)) ||
                Array.Exists(BuiltInTitleKeywords, kw => ContainsAtWordStart(title, kw)))
            {
                excluded = true;
                reason = "Paused — the window title looks like a sign-in or password page";
            }
        }

        if (excluded != _currentlyExcluded || reason != _currentReason)
        {
            _currentlyExcluded = excluded;
            _currentReason = reason;
            ExclusionChanged?.Invoke();
        }
    }
}
