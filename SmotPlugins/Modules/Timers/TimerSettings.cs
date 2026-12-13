// =====================================================================================
// Modules/Timers/TimerSettings.cs  -  THE TIMER MODULE'S SAVED SETTINGS
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Lives in the plain `SmotPlugins` namespace (not ...Modules.Timers) so Configuration.cs can
// use it without a new `using` line, the same arrangement as MarketBoardSettings.
// Same config rules as Configuration.cs: public get/set properties, plain data only.
// =====================================================================================

using SmotPlugins.Modules.Timers;
using System;
using System.Collections.Generic;

namespace SmotPlugins;

public sealed class TimerSettings
{
    // Module-level schema version, for future migrations (see Configuration.Version).
    public int Version { get; set; } = 1;

    // Every saved timer. The engine works directly on this list.
    public List<TimerData> Timers { get; set; } = [];

    // How many timers you may have. The code ceiling is TimerEngine.HardMaxTimers (20).
    public int MaxTimers { get; set; } = 10;

    // Alerts for timers that finished while you were logged out, shown when you log in.
    public bool AlertOnLogin { get; set; } = true;

    // Make `deleteall` ask for confirmation first.
    public bool ConfirmDeleteAll { get; set; } = true;

    public bool OpenWindowOnCreate { get; set; } = true;
    public uint AlertSound { get; set; } = 1;   // game chat sound <se.1> to <se.16>

    // Defaults for every timer. A timer can override them (TimerData.Alerts / .Window).
    public AlertOptions DefaultAlerts { get; set; } = new();
    public WindowOptions DefaultWindow { get; set; } = new();

    // Plugin-wide: keep timer windows visible when the game hides its UI (cutscenes, Esc-UI-off).
    public bool KeepVisibleWhenUiHidden { get; set; }

    // ---- Display -------------------------------------------------------------------
    public TimePrecision Precision { get; set; } = TimePrecision.Seconds;
    public bool ShowProgressBar { get; set; }
    public bool ColorChange { get; set; }
    public int ColorThresholdSeconds { get; set; } = 30;       // countdowns recolor in their last N seconds
    public uint WarningColor { get; set; } = 0xFF5050FF;       // ImGui colors are packed A-B-G-R
    public uint FinishedColor { get; set; } = 0xFF50C850;

    // A METHOD, not a property, on purpose: the config serializer saves properties, and this
    // is a calculation, not data.
    public int GetMaxTimers() => Math.Clamp(MaxTimers, 1, TimerEngine.HardMaxTimers);
}
