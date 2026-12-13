// =====================================================================================
// Modules/Timers/Logic/DurationParser.cs  -  TURNS "1h30m" INTO A TimeSpan
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
// Accepted: 90s   5m   1h   1h30m   1h30m15s   1:30:00 (h:m:s)   5:00 (m:s)
// IDEA: TRY-PARSE. Bad input is normal for anything a human types, so instead of throwing an
// exception the method returns true/false plus a friendly message. Same shape as int.TryParse.
// =====================================================================================

using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SmotPlugins.Modules.Timers;

public static class DurationParser
{
    private const string UsageHint = "Use a unit, e.g. 90s, 5m, 1h30m or 1:30:00.";

    private static readonly Regex Units = new(
        @"^(?:(?<h>\d{1,7})h)?(?:(?<m>\d{1,9})m)?(?:(?<s>\d{1,10})s)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryParse(string text, out TimeSpan result, out string error)
    {
        result = TimeSpan.Zero;
        error = "";
        text = text.Trim();

        long totalSeconds;
        if (text.Contains(':'))
        {
            var parts = text.Split(':');
            if (parts.Length is < 2 or > 3 || !TryAll(parts, out var n))
            {
                error = "Couldn't read that time. " + UsageHint;
                return false;
            }
            totalSeconds = parts.Length == 2 ? n[0] * 60 + n[1] : n[0] * 3600 + n[1] * 60 + n[2];
        }
        else
        {
            var match = Units.Match(text);
            if (text.Length == 0 || !match.Success)
            {
                error = "Couldn't read that time. " + UsageHint;
                return false;
            }
            totalSeconds = Group(match, "h") * 3600 + Group(match, "m") * 60 + Group(match, "s");
        }

        if (totalSeconds < 1) { error = "A timer must be at least 1 second long."; return false; }
        if (totalSeconds > TimerEngine.MaxDuration.TotalSeconds) { error = "A timer can be at most 30 days long."; return false; }

        result = TimeSpan.FromSeconds(totalSeconds);
        return true;
    }

    private static long Group(Match m, string name) =>
        m.Groups[name].Success ? long.Parse(m.Groups[name].Value, CultureInfo.InvariantCulture) : 0;

    private static bool TryAll(string[] parts, out long[] numbers)
    {
        numbers = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length is 0 or > 9 || !long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        return true;
    }
}
