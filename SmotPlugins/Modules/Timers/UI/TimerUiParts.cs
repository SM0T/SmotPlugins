// =====================================================================================
// Modules/Timers/UI/TimerUiParts.cs  -  PIECES SHARED BY THE TIMER WINDOWS
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
// =====================================================================================

using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmotPlugins.Shared;

namespace SmotPlugins.Modules.Timers;

// What a timer's number looks like. Used by the list window and every timer window.
internal static class TimerDisplay
{
    public static string Text(TimerEngine engine, TimerData t, TimerSettings s, DateTime now) =>
        TimerFormat.Clock(engine.DisplayTicks(t, now), s.Precision, roundUp: t.Type != TimerType.Stopwatch);

    // null = draw in the normal text color.
    public static Vector4? Color(TimerEngine engine, TimerData t, TimerSettings s, DateTime now)
    {
        if (!s.ColorChange) return null;
        if (t.State == TimerState.Finished) return ImGui.ColorConvertU32ToFloat4(s.FinishedColor);

        if (t.Type != TimerType.Stopwatch && t.State == TimerState.Running &&
            engine.DisplayTicks(t, now) <= s.ColorThresholdSeconds * TimeSpan.TicksPerSecond)
            return ImGui.ColorConvertU32ToFloat4(s.WarningColor);

        return null;
    }
}

// The option checkboxes/radios used in BOTH the global settings and each timer's own options.
// IDEA: write a settings group ONCE and reuse it. "Defaults" and "this timer's override" are the
// same controls pointed at different objects. Each returns true if the player changed something.
internal static class TimerOptionControls
{
    public static bool Alerts(AlertOptions a)
    {
        var changed = false;
        changed |= UiHelpers.Check("Chat message##alertchat", a.Chat, v => a.Chat = v);
        ImGui.SameLine();
        changed |= UiHelpers.Check("Toast##alerttoast", a.Toast, v => a.Toast = v, "A banner message in the middle of the screen.");
        ImGui.SameLine();
        changed |= UiHelpers.Check("Sound##alertsound", a.Sound, v => a.Sound = v, "Plays a game chat sound. Pick which one in the timer settings.");
        ImGui.SameLine();
        changed |= UiHelpers.Check("Flash window##alertflash", a.Flash, v => a.Flash = v, "Flashes the timer's window border. Opens the window if it was closed.");
        return changed;
    }

    public static bool Window(WindowOptions w)
    {
        var changed = false;
        changed |= UiHelpers.Check("Locked##winlock", w.Locked, v => w.Locked = v, "Can't be moved or resized.");
        ImGui.SameLine();
        changed |= UiHelpers.Check("Click-through##winclick", w.ClickThrough, v => w.ClickThrough = v,
            "Mouse clicks pass straight through to the game. The window's buttons can't be used while this is on.");
        ImGui.SameLine();
        changed |= UiHelpers.Check("Compact##wincompact", w.Compact, v => w.Compact = v,
            "No title bar, just the time. Close it from the list window or with /smottimer window <name>.");
        return changed;
    }

    public static bool LogOff(TimerData t)
    {
        var changed = false;
        changed |= Radio(t, "Keep running", LogOffAction.Continuous,
            "The timer keeps counting on real time while you're logged off or the game is closed.");
        changed |= Radio(t, "Reset and restart when I'm back", LogOffAction.ResetAndRestart,
            "Goes back to its set time (stopwatches to 0) and starts running again when you log in.");
        changed |= Radio(t, "Pause until I'm back", LogOffAction.Pause,
            "Freezes when you log off or the game closes, and carries on when you log in. Timers you paused yourself stay paused.");
        changed |= Radio(t, "Stop and reset (don't restart)", LogOffAction.Stop,
            "Goes back to its set time and stays stopped until you start it yourself.");
        return changed;
    }

    private static bool Radio(TimerData t, string label, LogOffAction value, string help)
    {
        var pressed = ImGui.RadioButton(label, t.OnLogOff == value);
        if (pressed) t.OnLogOff = value;
        UiHelpers.HelpMarker(help);
        return pressed;
    }
}
