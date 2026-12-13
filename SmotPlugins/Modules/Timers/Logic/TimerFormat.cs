// =====================================================================================
// Modules/Timers/Logic/TimerFormat.cs  -  TIME -> TEXT
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
// =====================================================================================

using System;
using System.Globalization;

namespace SmotPlugins.Modules.Timers;

public static class TimerFormat
{
    private static long UnitTicks(TimePrecision p) => p switch
    {
        TimePrecision.Deciseconds => TimeSpan.TicksPerSecond / 10,
        TimePrecision.Centiseconds => TimeSpan.TicksPerSecond / 100,
        TimePrecision.Milliseconds => TimeSpan.TicksPerMillisecond,
        _ => TimeSpan.TicksPerSecond,
    };

    private static int Digits(TimePrecision p) => p switch
    {
        TimePrecision.Deciseconds => 1,
        TimePrecision.Centiseconds => 2,
        TimePrecision.Milliseconds => 3,
        _ => 0,
    };

    // hh:mm:ss, plus .d / .cc / .mmm depending on precision. Hours don't wrap at 24 (49:03:04 is fine).
    // IDEA: ROUND COUNTDOWNS UP. With roundUp, 0.4 s left shows 00:00:01, so the display only
    // reads 00:00:00 at the moment the timer is actually done. Elapsed time (stopwatch) is
    // truncated instead, so it never shows time that hasn't passed yet.
    public static string Clock(long ticks, TimePrecision precision, bool roundUp)
    {
        if (ticks < 0) ticks = 0;
        var unit = UnitTicks(precision);
        var units = roundUp ? (ticks + unit - 1) / unit : ticks / unit;

        var perSecond = TimeSpan.TicksPerSecond / unit;      // 1, 10, 100 or 1000
        var totalSeconds = units / perSecond;
        var fraction = units % perSecond;

        var text = string.Create(CultureInfo.InvariantCulture,
            $"{totalSeconds / 3600:00}:{totalSeconds % 3600 / 60:00}:{totalSeconds % 60:00}");
        if (precision != TimePrecision.Seconds)
            text += "." + fraction.ToString("D" + Digits(precision), CultureInfo.InvariantCulture);
        return text;
    }

    // "just now", "45 s ago", "12 min ago", "3 h 5 min ago", "2 d 4 h ago".
    public static string Ago(TimeSpan span)
    {
        if (span.TotalSeconds < 5) return "just now";
        if (span.TotalMinutes < 1) return $"{(int)span.TotalSeconds} s ago";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h {span.Minutes} min ago";
        return $"{(int)span.TotalDays} d {span.Hours} h ago";
    }
}
