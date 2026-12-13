// =====================================================================================
// Modules/Timers/Logic/TimerEngine.cs  -  ALL THE TIMER RULES, IN ONE PLAIN CLASS
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// IDEA: A "PURE" LOGIC CLASS. This file never asks the game or the OS what time it is, never
// draws anything, never prints to chat. The caller passes `nowUtc` in. That makes it
//   * testable (hand it any time you like and check the answer),
//   * reusable (the later hook-based timers can feed their own end times into it),
//   * liftable (it has no Dalamud references, so it can become its own plugin).
// The module around it does the talking to the game; this class just knows the rules.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;

namespace SmotPlugins.Modules.Timers;

// Something worth telling the player: a countdown ended, or a loop completed `Cycles` times.
public readonly record struct TimerEvent(TimerData Timer, int Cycles, DateTime AtUtc, bool Finished);

public sealed class TimerEngine
{
    public const int HardMaxTimers = 20;          // code ceiling; the settings value goes up to this
    public const int MaxLapsPerTimer = 100;
    public const int MaxNameLength = 40;
    public static readonly TimeSpan MaxDuration = TimeSpan.FromDays(30);

    private readonly List<TimerData> timers;      // the SAME list the config saves
    private readonly Func<int> getMaxTimers;      // read live so a settings change applies instantly
    private readonly List<TimerEvent> queue = new();

    public TimerEngine(List<TimerData> timers, Func<int> getMaxTimers)
    {
        this.timers = timers;
        this.getMaxTimers = getMaxTimers;
    }

    public IReadOnlyList<TimerData> Timers => timers;
    public int Limit => Math.Clamp(getMaxTimers(), 1, HardMaxTimers);

    // =================================================================================
    // READING A TIMER (what the windows and `list` show)
    // =================================================================================

    public long ElapsedTicks(TimerData t, DateTime nowUtc)
    {
        var elapsed = t.AccumulatedTicks;
        if (t.State == TimerState.Running)
            elapsed += Math.Max(0, nowUtc.Ticks - t.RunStartUtcTicks);
        return elapsed;
    }

    // IDEA: A LOOP IS JUST "ELAPSED / CYCLE LENGTH". Because elapsed time only ever grows,
    // the number of finished cycles is a division, and the next one always lands exactly on a
    // multiple of the cycle length. No drift, and no per-cycle bookkeeping to get wrong.
    public int CompletedCycles(TimerData t, long elapsedTicks)
    {
        if (t.SetTicks <= 0) return 0;
        var cycles = elapsedTicks / t.SetTicks;

        switch (t.Type)
        {
            case TimerType.Countdown:
                return cycles >= 1 ? 1 : 0;
            case TimerType.Loop:
                if (t.LoopLimit > 0) cycles = Math.Min(cycles, t.LoopLimit);
                return (int)Math.Min(cycles, int.MaxValue);
            default:
                return 0;
        }
    }

    public int CompletedCycles(TimerData t, DateTime nowUtc) => CompletedCycles(t, ElapsedTicks(t, nowUtc));

    // The number the window shows: stopwatch counts up, countdown and loop count down.
    public long DisplayTicks(TimerData t, DateTime nowUtc)
    {
        var elapsed = ElapsedTicks(t, nowUtc);
        switch (t.Type)
        {
            case TimerType.Stopwatch:
                return elapsed;
            case TimerType.Countdown:
                return Math.Max(0, t.SetTicks - elapsed);
            default:
                if (t.SetTicks <= 0 || t.State == TimerState.Finished) return 0;
                return t.SetTicks - (elapsed % t.SetTicks);
        }
    }

    // 0..1 for the optional progress bar.
    public double Progress(TimerData t, DateTime nowUtc)
    {
        if (t.SetTicks <= 0) return 0;
        if (t.State == TimerState.Finished) return 1;
        var elapsed = ElapsedTicks(t, nowUtc);
        var into = t.Type == TimerType.Loop ? elapsed % t.SetTicks : Math.Min(elapsed, t.SetTicks);
        return Math.Clamp((double)into / t.SetTicks, 0, 1);
    }

    // =================================================================================
    // FINDING AND NAMING
    // =================================================================================

    // "3" = third timer in the list; anything else is a name (case-insensitive).
    public TimerData? Find(string token)
    {
        token = token.Trim();
        if (token.Length == 0) return null;
        if (int.TryParse(token, out var number))
            return number >= 1 && number <= timers.Count ? timers[number - 1] : null;
        return timers.FirstOrDefault(t => t.Name.Equals(token, StringComparison.OrdinalIgnoreCase));
    }

    // IDEA: VALIDATE AT THE DOOR. Every rule about names lives here, so no other code has to
    // worry about bad names. Each rule exists for a reason: digits-only would clash with
    // "pick by number", and > is the separator in `rename <old> > <new>`.
    public (bool Ok, string Message) ValidateName(string name, TimerData? except = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return (false, "A timer needs a name.");
        if (name.Length > MaxNameLength) return (false, $"Names can be at most {MaxNameLength} characters.");
        if (name.Contains('>') || name.Contains('"')) return (false, "Names can't contain > or \" characters.");
        if (name.All(char.IsDigit)) return (false, "A name can't be only digits: a bare number picks a timer by its list position.");
        if (timers.Any(t => !ReferenceEquals(t, except) && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return (false, $"There's already a timer called \"{name}\".");
        return (true, "");
    }

    private string AutoName()
    {
        for (var i = 1; ; i++)
        {
            var candidate = $"Timer {i}";
            if (!timers.Any(t => t.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase))) return candidate;
        }
    }

    // =================================================================================
    // CREATING AND CHANGING TIMERS. Each returns (ok, message) so the caller can just print
    // the message, the same pattern the market board's GroupManager uses.
    // =================================================================================

    // A new timer starts running immediately. `duration` is ignored for a stopwatch.
    public (bool Ok, string Message, TimerData? Timer) Create(TimerType type, DateTime nowUtc,
        TimeSpan duration, string? name, int loopLimit = 0, ulong characterId = 0)
    {
        if (timers.Count >= Limit)
            return (false, $"Timer limit reached ({Limit}). Raise it in /smottimer config (up to {HardMaxTimers}) or delete one.", null);

        name = string.IsNullOrWhiteSpace(name) ? AutoName() : name.Trim();
        var check = ValidateName(name);
        if (!check.Ok) return (false, check.Message, null);

        if (type != TimerType.Stopwatch && (duration <= TimeSpan.Zero || duration > MaxDuration))
            return (false, "A duration must be between 1 second and 30 days.", null);

        var timer = new TimerData
        {
            Name = name,
            Type = type,
            CharacterId = characterId,
            SetTicks = type == TimerType.Stopwatch ? 0 : duration.Ticks,
            LoopLimit = type == TimerType.Loop ? Math.Max(0, loopLimit) : 0,
            State = TimerState.Running,
            RunStartUtcTicks = nowUtc.Ticks,
        };
        timers.Add(timer);
        return (true, $"Started \"{name}\".", timer);
    }

    public (bool Ok, string Message) Pause(TimerData t, DateTime nowUtc)
    {
        Settle(nowUtc);   // it may have just finished; don't pause a finished timer
        if (t.State != TimerState.Running) return (false, $"\"{t.Name}\" isn't running.");
        PauseAt(t, nowUtc);
        return (true, $"Paused \"{t.Name}\".");
    }

    public (bool Ok, string Message) Resume(TimerData t, DateTime nowUtc)
    {
        Settle(nowUtc);
        if (t.State == TimerState.Running) return (false, $"\"{t.Name}\" is already running.");
        if (t.State == TimerState.Finished) return (false, $"\"{t.Name}\" has finished. Use restart or reset.");
        StartRunning(t, nowUtc);
        return (true, $"Resumed \"{t.Name}\".");
    }

    public (bool Ok, string Message) Reset(TimerData t)
    {
        ResetCore(t);
        return (true, $"Reset \"{t.Name}\".");
    }

    public int ResetAll()
    {
        foreach (var t in timers) ResetCore(t);
        return timers.Count;
    }

    // Reset and run again straight away.
    public (bool Ok, string Message) Restart(TimerData t, DateTime nowUtc)
    {
        ResetCore(t);
        StartRunning(t, nowUtc);
        return (true, $"Restarted \"{t.Name}\".");
    }

    public (bool Ok, string Message) Rename(TimerData t, string newName)
    {
        newName = newName.Trim();
        var check = ValidateName(newName, except: t);
        if (!check.Ok) return check;
        var old = t.Name;
        t.Name = newName;
        return (true, $"Renamed \"{old}\" to \"{newName}\".");
    }

    public (bool Ok, string Message) Delete(TimerData t)
    {
        timers.Remove(t);
        return (true, $"Deleted \"{t.Name}\".");
    }

    public int DeleteAll()
    {
        var count = timers.Count;
        timers.Clear();
        return count;
    }

    // `clear`: dismiss finished timers. They stay in the list (and can be restarted); only
    // their windows close.
    public int ClearFinished()
    {
        var count = 0;
        foreach (var t in timers.Where(t => t.State == TimerState.Finished))
        {
            t.WindowOpen = false;
            count++;
        }
        return count;
    }

    public (bool Ok, string Message) Lap(TimerData t, DateTime nowUtc, TimePrecision precision)
    {
        if (t.Type != TimerType.Stopwatch) return (false, "Laps only work on stopwatches.");
        if (t.State != TimerState.Running) return (false, $"\"{t.Name}\" isn't running.");
        if (t.LapTotals.Count >= MaxLapsPerTimer)
            return (false, $"A stopwatch holds {MaxLapsPerTimer} laps. Reset it to start over.");

        var total = ElapsedTicks(t, nowUtc);
        var previous = t.LapTotals.Count > 0 ? t.LapTotals[^1] : 0;
        t.LapTotals.Add(total);
        return (true, $"Lap {t.LapTotals.Count}: {TimerFormat.Clock(total - previous, precision, false)} " +
                      $"(total {TimerFormat.Clock(total, precision, false)})");
    }

    // =================================================================================
    // THE HEARTBEAT OF THE ENGINE: Tick. Call it every frame (it is cheap) or every second.
    // Returns the alerts that became due. A timer that finished while the game was closed is
    // reported the same way, with an old AtUtc, so "finished 12 min ago" falls out for free.
    // =================================================================================
    public IReadOnlyList<TimerEvent> Tick(DateTime nowUtc)
    {
        Settle(nowUtc);
        if (queue.Count == 0) return Array.Empty<TimerEvent>();
        var due = queue.ToArray();
        queue.Clear();
        return due;
    }

    // Brings every running countdown/loop up to date at `nowUtc`: announces finished cycles
    // (once, thanks to AlertedCycles) and freezes anything that has completely finished.
    private void Settle(DateTime nowUtc)
    {
        foreach (var t in timers)
        {
            if (t.State != TimerState.Running || t.Type == TimerType.Stopwatch) continue;

            var cycles = CompletedCycles(t, nowUtc);
            var finished = t.Type == TimerType.Countdown
                ? cycles >= 1
                : t.LoopLimit > 0 && cycles >= t.LoopLimit;

            if (cycles > t.AlertedCycles)
            {
                // Exactly when the newest cycle ended: run start + (time still owed to reach it).
                var at = new DateTime(t.RunStartUtcTicks + (t.SetTicks * cycles - t.AccumulatedTicks), DateTimeKind.Utc);
                queue.Add(new TimerEvent(t, cycles - t.AlertedCycles, at, finished));
                t.AlertedCycles = cycles;
                t.LastCycleUtcTicks = at.Ticks;
            }

            if (finished)
            {
                // Freeze at exactly the finishing line so the display and math stay tidy.
                t.AccumulatedTicks = t.SetTicks * cycles;
                t.RunStartUtcTicks = 0;
                t.State = TimerState.Finished;
            }
        }
    }

    // =================================================================================
    // LOG-OFF AND LOGIN. These implement the four LogOffAction choices.
    // `atUtc` is a parameter (not "now") on purpose: after a crash the module calls
    // ApplyLogOff later with the time the game was last seen alive, so a "Pause" timer is
    // paused AT that moment and the closed-game gap isn't counted.
    // =================================================================================

    // `characterId` is the character leaving the world. Shared timers (CharacterId 0) react
    // to anyone; character-tied timers only to their own character.
    public int ApplyLogOff(DateTime atUtc, ulong characterId)
    {
        Settle(atUtc);
        var touched = 0;
        foreach (var t in timers.Where(t => InScope(t, characterId)))
        {
            switch (t.OnLogOff)
            {
                case LogOffAction.Pause:
                    if (t.State == TimerState.Running)
                    {
                        PauseAt(t, atUtc);
                        t.PausedByLogOff = true;   // so login resumes it, but not hand-paused ones
                        touched++;
                    }
                    break;

                case LogOffAction.ResetAndRestart:
                    ResetCore(t);
                    t.PendingRestart = true;       // armed: starts on the next matching login
                    touched++;
                    break;

                case LogOffAction.Stop:
                    ResetCore(t);                  // reset and stay stopped
                    touched++;
                    break;
            }
        }
        return touched;
    }

    public int ApplyLogIn(DateTime nowUtc, ulong characterId)
    {
        var touched = 0;
        foreach (var t in timers.Where(t => InScope(t, characterId)))
        {
            if (!t.PausedByLogOff && !t.PendingRestart) continue;
            StartRunning(t, nowUtc);   // also clears both flags
            touched++;
        }
        return touched;
    }

    private static bool InScope(TimerData t, ulong characterId) => t.CharacterId == 0 || t.CharacterId == characterId;

    // =================================================================================
    // PRIVATE HELPERS
    // =================================================================================

    private static void StartRunning(TimerData t, DateTime nowUtc)
    {
        t.RunStartUtcTicks = nowUtc.Ticks;
        t.State = TimerState.Running;
        t.PausedByLogOff = false;
        t.PendingRestart = false;
    }

    // Freeze the timer as of `atUtc`: bank the elapsed time and stop the clock.
    private static void PauseAt(TimerData t, DateTime atUtc)
    {
        t.AccumulatedTicks += Math.Max(0, atUtc.Ticks - t.RunStartUtcTicks);
        t.RunStartUtcTicks = 0;
        t.State = TimerState.Paused;
    }

    private static void ResetCore(TimerData t)
    {
        t.AccumulatedTicks = 0;
        t.RunStartUtcTicks = 0;
        t.State = TimerState.Paused;
        t.AlertedCycles = 0;
        t.LastCycleUtcTicks = 0;
        t.LapTotals.Clear();
        t.PausedByLogOff = false;
        t.PendingRestart = false;
    }
}
