// =====================================================================================
// Modules/Timers/Logic/TimerModels.cs  -  THE DATA THE TIMER MODULE SAVES
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Plain data only: no Dalamud, no ImGui. That is what lets the engine live on its own and
// even be lifted out into a separate plugin later.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace SmotPlugins.Modules.Timers;

// IDEA: ENUMS ARE SAVED AS NUMBERS. The config file stores an enum as its number, so the
// explicit numbers below are part of the FILE FORMAT. Only ever ADD new values at the end;
// reordering or renumbering silently turns every saved "Pause" into something else.
// (Cheap to get right now, a nasty bug to find later.)
public enum TimerType { Stopwatch = 0, Countdown = 1, Loop = 2 }

// Only three states. "Stopped" is not a state: it is just Paused with nothing elapsed.
public enum TimerState { Running = 0, Paused = 1, Finished = 2 }

// What a timer does when its character logs off (or the game closes / crashes).
public enum LogOffAction
{
    Continuous = 0,       // keep running on real time
    ResetAndRestart = 1,  // back to the set time (stopwatch: 0) and running again on login
    Pause = 2,            // freeze, resume on login
    Stop = 3,             // reset, and do NOT start on login
}

public enum TimePrecision { Seconds = 0, Deciseconds = 1, Centiseconds = 2, Milliseconds = 3 }

// Which alerts fire when a timer finishes. Several can be on at once (checkboxes).
public sealed class AlertOptions
{
    public bool Chat { get; set; } = true;
    public bool Toast { get; set; }
    public bool Sound { get; set; }
    public bool Flash { get; set; }     // flash the timer's window

    public AlertOptions Clone() => (AlertOptions)MemberwiseClone();
}

// How a timer window behaves.
public sealed class WindowOptions
{
    public bool Locked { get; set; }        // can't be moved or resized
    public bool ClickThrough { get; set; }  // mouse clicks pass through to the game
    public bool Compact { get; set; }       // no title bar, just the time

    public WindowOptions Clone() => (WindowOptions)MemberwiseClone();
}

// ONE saved timer. Everything the engine needs to know is in here, so saving the list of
// these is saving the whole timer system.
public sealed class TimerData
{
    // Internal identity. Never shown. Window IDs and saved layout hang off this, NOT the name,
    // so renaming a timer can't lose its window position.
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";
    public TimerType Type { get; set; }

    // 0 = shared by every character. Otherwise the content ID of the one character it belongs to.
    public ulong CharacterId { get; set; }

    // Countdown length, or one loop cycle. 0 for a stopwatch.
    public long SetTicks { get; set; }

    // Loop only: stop after this many cycles. 0 = forever.
    public int LoopLimit { get; set; }

    public TimerState State { get; set; } = TimerState.Paused;

    // IDEA: STORE TIMESTAMPS, NOT "TIME LEFT". Elapsed time is
    //     AccumulatedTicks + (now - RunStartUtcTicks)   while running,
    //     AccumulatedTicks                              while paused.
    // Nothing has to tick or be saved every frame. The timer survives closing the window,
    // relogging and restarting the game, because the clock keeps moving without us.
    // All times are UTC ticks (long) so time zones and daylight saving can never bite.
    public long AccumulatedTicks { get; set; }
    public long RunStartUtcTicks { get; set; }

    // How many finished cycles have already been announced. Lets a loop that was away for
    // an hour announce "finished 314 times" once, instead of 314 times.
    public int AlertedCycles { get; set; }

    // When the most recent cycle (or the countdown) finished, for "finished 12 min ago".
    public long LastCycleUtcTicks { get; set; }

    public LogOffAction OnLogOff { get; set; } = LogOffAction.Continuous;

    // Set only when WE paused it because of a log-off, so login resumes it. A timer you
    // paused by hand never has this flag and stays paused.
    public bool PausedByLogOff { get; set; }

    // Set by ResetAndRestart: "start me again the next time my character logs in".
    public bool PendingRestart { get; set; }

    // Whether this timer's own window is open. (Position and size are remembered by ImGui
    // itself, keyed by the window's stable ID.)
    public bool WindowOpen { get; set; }

    // null = use the global defaults from the settings. Non-null = this timer's own override.
    public AlertOptions? Alerts { get; set; }
    public WindowOptions? Window { get; set; }

    // Stopwatch laps, stored as the TOTAL elapsed ticks at each lap. A lap's own time is the
    // difference between neighbours, so storing totals keeps the data simple.
    public List<long> LapTotals { get; set; } = new();
}
