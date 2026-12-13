// =====================================================================================
// Modules/Timers/TimerModule.cs  -  THE GLUE FOR THE TIMER FEATURE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Implements IModule, the same shape as MarketBoardModule. This is the ONLY timer file that
// talks to the game: chat commands, login/log-off events, the per-frame update, alerts.
// All the actual rules live in TimerEngine, which just gets told what time it is.
// =====================================================================================

using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SmotPlugins.Modules.Timers;

public sealed class TimerModule : IModule
{
    private const string CommandName = "/smottimer";
    private const string Prefix = "[Timers]";
    private const double TickSeconds = 0.25;   // how often we check for finished timers
    private const double BeatSeconds = 5;      // how often we write the "last seen alive" heartbeat

    private static readonly string[] HelpLines =
    {
        "/smottimer : open or close the timer list",
        "/smottimer start <duration> [name] : countdown, e.g. 5m, 90s, 1h30m, 1:30:00",
        "/smottimer sw [name] : stopwatch",
        "/smottimer loop <duration> [name] [runs] : repeating countdown (put a name that ends in a number in quotes)",
        "/smottimer pause|resume|reset|restart <name|#> : control one timer",
        "/smottimer resetall : reset every timer, even running ones",
        "/smottimer lap [name|#] : record a stopwatch lap",
        "/smottimer rename <name|#> > <new name>",
        "/smottimer clear : dismiss finished timers (they stay in the list)",
        "/smottimer delete <name|#> | deleteall : remove timers",
        "/smottimer list [all|active|inactive] (or on/off)",
        "/smottimer window [name|#] | window all on|off : timer windows",
        "/smottimer config : settings",
    };

    private readonly Configuration config;
    private readonly WindowSystem windows;
    private readonly List<TimerEvent> held = [];   // alerts that came due while nobody was logged in

    private TimerEngine engine = null!;
    private HeartbeatFile heartbeat = null!;
    private ITimerWindows ui = new NoTimerWindows();

    private long processStartTicks;
    private DateTime lastTick = DateTime.MinValue;
    private DateTime lastBeat = DateTime.MinValue;
    private bool loggedIn;
    private bool loginPending;      // a login happened; finish it once the character ID is readable
    private ulong currentChar;
    private bool updateFaulted;

    private TimerSettings S => config.Timers;

    public string Id => "timers";             // saved in config: NEVER change after release
    public string Name => "Timers";
    public string Description => "Timers, stopwatches and loops that survive restarts and log-offs.";

    // The character currently logged in (0 = none). The windows use it for "this character only".
    internal ulong CurrentCharacterId => currentChar;

    public TimerModule(Configuration config, WindowSystem windows)
    {
        this.config = config;
        this.windows = windows;
    }

    public void Enable()
    {
        engine = new TimerEngine(S.Timers, S.GetMaxTimers);
        heartbeat = new HeartbeatFile(Plugin.PluginInterface.GetPluginConfigDirectory());
        processStartTicks = HeartbeatFile.CurrentProcessStartUtcTicks();

        ui = new TimerWindowManager(config, windows, engine, () => currentChar, PlaySound);

        CatchUpAfterClosedGame();

        Plugin.Framework.Update += OnUpdate;
        Plugin.ClientState.Login += OnLogin;
        Plugin.ClientState.Logout += OnLogout;

        Plugin.CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Timers, stopwatches and loops. Type /smottimer help for all commands.",
        });

        // If the module is switched on while already in the world, treat it like a login.
        loginPending = Plugin.ClientState.IsLoggedIn;
        ui.Sync();
    }

    // Disable must be the exact mirror of Enable. If Enable adds it, Disable removes it.
    public void Disable()
    {
        Plugin.CommandManager.RemoveHandler(CommandName);
        Plugin.ClientState.Logout -= OnLogout;
        Plugin.ClientState.Login -= OnLogin;
        Plugin.Framework.Update -= OnUpdate;

        if (engine is not null)
        {
            // One last "seen alive" stamp, so a clean exit is remembered exactly like a crash.
            WriteHeartbeat(DateTime.UtcNow);
            config.Save();
        }

        ui.Dispose();
        ui = new NoTimerWindows();
        held.Clear();
        loggedIn = false;
        loginPending = false;
    }

    public void Open() => ui.OpenMain();

    public void Dispose() { }

    // =================================================================================
    // THE GAME CLOSED OR CRASHED SINCE LAST TIME
    // The heartbeat tells us when the previous game session last proved it was alive and who was
    // logged in. If that session is over, apply the log-off rules AS OF that moment, so a
    // "Pause" timer didn't count the time the game was closed. (If it is the SAME session, the
    // plugin was just reloaded and nothing needs doing.)
    // =================================================================================
    private void CatchUpAfterClosedGame()
    {
        var snapshot = heartbeat.Read();
        if (snapshot is null || !snapshot.LoggedIn || HeartbeatFile.IsSameSession(snapshot)) return;

        engine.ApplyLogOff(new DateTime(snapshot.LastAliveUtcTicks, DateTimeKind.Utc), snapshot.CharacterId);
        config.Save();
    }

    // =================================================================================
    // THE PER-FRAME LOOP
    // =================================================================================
    private void OnUpdate(IFramework framework)
    {
        try
        {
            var now = DateTime.UtcNow;

            if (loginPending) TryCompleteLogin(now);

            if ((now - lastTick).TotalSeconds >= TickSeconds)
            {
                lastTick = now;
                HandleDue(engine.Tick(now));
            }

            if ((now - lastBeat).TotalSeconds >= BeatSeconds)
            {
                lastBeat = now;
                WriteHeartbeat(now);
            }
        }
        catch (Exception ex)
        {
            // Log once, not 60 times a second.
            if (!updateFaulted) Plugin.Log.Error(ex, "Timer update failed");
            updateFaulted = true;
        }
    }

    private void OnLogin() => loginPending = true;

    // IDEA: DON'T TRUST EVENT TIMING. The Login event can fire a moment before the character ID
    // is readable, so the event only raises a flag and the next frame finishes the job once the
    // ID is really there.
    private void TryCompleteLogin(DateTime now)
    {
        if (!Plugin.ClientState.IsLoggedIn) return;
        var id = Plugin.PlayerState.ContentId;
        if (id == 0) return;

        loginPending = false;
        loggedIn = true;
        currentChar = id;

        engine.ApplyLogIn(now, id);
        config.Save();

        if (held.Count > 0)
        {
            if (S.AlertOnLogin) Deliver(held, away: true);
            held.Clear();
        }

        WriteHeartbeat(now);
    }

    private void OnLogout(int type, int code)
    {
        loginPending = false;
        if (!loggedIn) return;

        var now = DateTime.UtcNow;
        engine.ApplyLogOff(now, currentChar);   // uses the character we remembered at login
        config.Save();
        loggedIn = false;
        WriteHeartbeat(now);
    }

    private void WriteHeartbeat(DateTime now) => heartbeat.Write(new HeartbeatSnapshot
    {
        LastAliveUtcTicks = now.Ticks,
        ProcessStartUtcTicks = processStartTicks,
        CharacterId = loggedIn ? currentChar : 0,
        LoggedIn = loggedIn,
    });

    // =================================================================================
    // ALERTS
    // =================================================================================
    private void HandleDue(IReadOnlyList<TimerEvent> events)
    {
        if (events.Count == 0) return;
        config.Save();                                  // the engine updated AlertedCycles
        if (!loggedIn) { held.AddRange(events); return; }   // chat doesn't exist yet: hold until login
        Deliver(events, away: false);
    }

    private void Deliver(IReadOnlyList<TimerEvent> events, bool away)
    {
        var playSound = false;
        foreach (var ev in events)
        {
            if (!engine.Timers.Contains(ev.Timer)) continue;   // deleted while the alert was waiting

            var options = ev.Timer.Alerts ?? S.DefaultAlerts;
            var text = Describe(ev, away);

            if (options.Chat) Say(text);
            if (options.Toast) Plugin.ToastGui.ShowNormal(text);
            if (options.Sound) playSound = true;   // one sound for the whole batch, not one per timer
            if (options.Flash) ui.Flash(ev.Timer);
        }
        if (playSound) PlaySound();
    }

    // "tea" finished. / "loop" finished 314 times, last 12 min ago.
    private static string Describe(TimerEvent ev, bool away)
    {
        var t = ev.Timer;
        string what;
        if (t.Type == TimerType.Countdown) what = "finished";
        else if (ev.Finished) what = $"finished all {t.AlertedCycles} runs";
        else if (ev.Cycles == 1) what = $"completed run {t.AlertedCycles}";
        else what = $"finished {ev.Cycles} times";

        var ago = TimerFormat.Ago(DateTime.UtcNow - ev.AtUtc);
        return away ? $"\"{t.Name}\" {what}, {(ev.Cycles > 1 || t.Type == TimerType.Loop ? "last " : "")}{ago}."
                    : $"\"{t.Name}\" {what}.";
    }

    private void PlaySound()
    {
        // Chat sound effects <se.1> to <se.16>. If a game update ever moves this call, only this
        // one method needs fixing; everything else keeps working.
        try { FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.PlayChatSoundEffect(S.AlertSound); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "Couldn't play the alert sound"); }
    }

    // =================================================================================
    // CHAT COMMAND:  /smottimer <subcommand> [arguments]
    // Same approach as /smotmb: first word = subcommand, the rest is the argument, so timer
    // names can contain spaces.
    // =================================================================================
    private void OnCommand(string command, string args)
    {
        CommandParsing.SplitFirst(args, out var sub, out var rest);
        sub = sub.ToLowerInvariant();
        var now = DateTime.UtcNow;

        switch (sub)
        {
            case "":
                ui.ToggleMain();
                break;

            case "help":
                foreach (var line in HelpLines) Say(line);
                break;

            case "config":
                ui.ToggleSettings();
                break;

            case "start":
                {
                    CommandParsing.SplitFirst(rest, out var durationText, out var name);
                    if (!DurationParser.TryParse(durationText, out var duration, out var error)) { Say(error); break; }
                    CreateTimer(TimerType.Countdown, duration, CommandParsing.Unquote(name), 0);
                    break;
                }

            case "sw":
                CreateTimer(TimerType.Stopwatch, TimeSpan.Zero, CommandParsing.Unquote(rest), 0);
                break;

            case "loop":
                {
                    CommandParsing.SplitFirst(rest, out var durationText, out var tail);
                    if (!DurationParser.TryParse(durationText, out var duration, out var error)) { Say(error); break; }
                    if (!CommandParsing.TryParseLoopTail(tail, out var name, out var runs, out error)) { Say(error); break; }
                    CreateTimer(TimerType.Loop, duration, name, runs);
                    break;
                }

            case "pause":
            case "resume":
            case "reset":
            case "restart":
                {
                    var t = Target(rest);
                    if (t is null) break;
                    var result = sub switch
                    {
                        "pause" => engine.Pause(t, now),
                        "resume" => engine.Resume(t, now),
                        "reset" => engine.Reset(t),
                        _ => engine.Restart(t, now),
                    };
                    config.Save();
                    Say(result.Message);
                    break;
                }

            case "resetall":
                Say($"Reset {engine.ResetAll()} timer(s).");
                config.Save();
                break;

            case "lap":
                DoLap(rest, now);
                break;

            case "rename":
                {
                    if (!CommandParsing.TrySplitRename(rest, out var targetText, out var newName))
                    { Say("Usage: /smottimer rename <name|#> > <new name>"); break; }
                    var t = Target(targetText);
                    if (t is null) break;
                    var result = engine.Rename(t, newName);
                    if (result.Ok) config.Save();
                    Say(result.Message);
                    break;
                }

            case "clear":
                {
                    var count = engine.ClearFinished();
                    config.Save();
                    ui.Sync();
                    Say(count == 0 ? "No finished timers." : $"Dismissed {count} finished timer(s).");
                    break;
                }

            case "delete":
                {
                    if (rest.Length == 0) { Say("Usage: /smottimer delete <name|#>"); break; }
                    var t = Target(rest);
                    if (t is null) break;
                    Say(engine.Delete(t).Message);
                    config.Save();
                    ui.Sync();
                    break;
                }

            case "deleteall":
                {
                    var count = engine.Timers.Count;
                    if (count == 0) { Say("You have no timers."); break; }
                    if (S.ConfirmDeleteAll && !rest.Equals("confirm", StringComparison.OrdinalIgnoreCase))
                    { Say($"This deletes all {count} timer(s). Type /smottimer deleteall confirm to go ahead."); break; }
                    engine.DeleteAll();
                    config.Save();
                    ui.Sync();
                    Say($"Deleted {count} timer(s).");
                    break;
                }

            case "list":
                DoList(rest, now);
                break;

            case "window":
                DoWindow(rest);
                break;

            default:
                Say("Unknown command. Type /smottimer help for the list.");
                break;
        }
    }

    private void CreateTimer(TimerType type, TimeSpan duration, string name, int runs)
    {
        var (ok, message, timer) = engine.Create(type, DateTime.UtcNow, duration, name, runs);
        if (ok && timer is not null)
        {
            timer.WindowOpen = S.OpenWindowOnCreate;
            config.Save();
            ui.Sync();
        }
        Say(message);
    }

    // A timer given by name or list number. With no argument it only works if there is exactly
    // one timer, which makes /smottimer pause enough in the common case.
    private TimerData? Target(string text)
    {
        text = CommandParsing.Unquote(text);
        if (text.Length == 0)
        {
            if (engine.Timers.Count == 1) return engine.Timers[0];
            Say(engine.Timers.Count == 0 ? "You have no timers yet."
                                         : "Which timer? Give a name or a list number (see /smottimer list).");
            return null;
        }

        var timer = engine.Find(text);
        if (timer is null) Say($"No timer called \"{text}\". See /smottimer list.");
        return timer;
    }

    private void DoLap(string rest, DateTime now)
    {
        TimerData? t;
        if (rest.Trim().Length == 0)
        {
            // No name: use the stopwatch that is running, if there is only one.
            var running = engine.Timers.Where(x => x.Type == TimerType.Stopwatch && x.State == TimerState.Running).ToList();
            if (running.Count != 1)
            {
                Say(running.Count == 0 ? "No stopwatch is running." : "More than one stopwatch is running. Give a name or list number.");
                return;
            }
            t = running[0];
        }
        else t = Target(rest);

        if (t is null) return;
        var result = engine.Lap(t, now, S.Precision);
        if (result.Ok) config.Save();
        Say(result.Message);
    }

    private void DoList(string filter, DateTime now)
    {
        filter = filter.Trim().ToLowerInvariant();
        Func<TimerData, bool> keep;
        switch (filter)
        {
            case "": case "all": keep = _ => true; break;
            case "active": case "on": keep = t => t.State == TimerState.Running; break;
            case "inactive": case "off": keep = t => t.State != TimerState.Running; break;
            default: Say("Usage: /smottimer list [all|active|inactive]"); return;
        }

        var shown = 0;
        for (var i = 0; i < engine.Timers.Count; i++)
        {
            var t = engine.Timers[i];
            if (!keep(t)) continue;
            Say(DescribeLine(i + 1, t, now));   // the number is the position in the FULL list, so it stays valid for commands
            shown++;
        }
        if (shown == 0) Say(engine.Timers.Count == 0 ? "You have no timers." : "No timers match.");
    }

    private string DescribeLine(int number, TimerData t, DateTime now)
    {
        var clock = TimerFormat.Clock(engine.DisplayTicks(t, now), S.Precision, roundUp: t.Type != TimerType.Stopwatch);
        var kind = t.Type switch
        {
            TimerType.Stopwatch => "stopwatch",
            TimerType.Countdown => "countdown",
            _ => $"loop, {engine.CompletedCycles(t, now)}{(t.LoopLimit > 0 ? "/" + t.LoopLimit : "")} done",
        };
        var scope = t.CharacterId == 0 ? "" : ", one character";
        return $"{number}. {t.Name} - {clock} ({kind}, {t.State.ToString().ToLowerInvariant()}{scope})";
    }

    private void DoWindow(string rest)
    {
        rest = rest.Trim();
        if (rest.Length == 0) { ui.ToggleMain(); return; }

        if (rest.StartsWith("all ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = rest[4..].Trim().ToLowerInvariant();
            if (arg is not ("on" or "off")) { Say("Usage: /smottimer window all on|off"); return; }
            foreach (var timer in engine.Timers) timer.WindowOpen = arg == "on";
            config.Save();
            ui.Sync();
            return;
        }

        var t = Target(rest);
        if (t is null) return;
        t.WindowOpen = !t.WindowOpen;
        config.Save();
        ui.Sync();
        Say($"\"{t.Name}\" window {(t.WindowOpen ? "opened" : "closed")}.");
    }

    // Print a line into the player's chat window.
    private static void Say(string message) => Plugin.ChatGui.Print($"{Prefix} {message}");
}
