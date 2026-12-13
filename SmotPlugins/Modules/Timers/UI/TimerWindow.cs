// =====================================================================================
// Modules/Timers/UI/TimerWindow.cs  -  ONE TIMER'S OWN WINDOW
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// One of these exists per timer that has its window open. Its title ends in "###SmotTimer_<id>":
// the part after ### is a stable ID built from the timer's internal ID (not its name), so
// renaming a timer keeps the window's position and size.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.Timers;

internal sealed class TimerWindow : Window
{
    private readonly TimerData timer;
    private readonly TimerEngine engine;
    private readonly Configuration config;
    private readonly Action onClosed;

    private DateTime flashUntil = DateTime.MinValue;
    private int pushedColors;
    private int pushedVars;

    private TimerSettings S => config.Timers;

    public TimerWindow(TimerData timer, TimerEngine engine, Configuration config, Action onClosed)
        : base($"{timer.Name}###SmotTimer_{timer.Id}")
    {
        this.timer = timer;
        this.engine = engine;
        this.config = config;
        this.onClosed = onClosed;

        Size = new Vector2(230, 120);
        SizeCondition = ImGuiCond.FirstUseEver;
        RespectCloseHotkey = false;   // Esc shouldn't close a timer you want to keep on screen
    }

    public void Flash() => flashUntil = DateTime.UtcNow.AddSeconds(4);

    // The X button (or hiding it from the list) lands here: remember that it's closed.
    public override void OnClose()
    {
        timer.WindowOpen = false;
        config.Save();
        onClosed();
    }

    // IDEA: PreDraw/PostDraw RUN BEFORE/AFTER the window itself, which is the only place to set
    // window flags and to push styles (like the flashing border) that apply to the window frame.
    public override void PreDraw()
    {
        WindowName = $"{timer.Name}###SmotTimer_{timer.Id}";   // follows renames

        var o = timer.Window ?? S.DefaultWindow;
        var flags = ImGuiWindowFlags.None;
        if (o.Locked) flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        if (o.ClickThrough) flags |= ImGuiWindowFlags.NoMouseInputs;
        if (o.Compact) flags |= ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize;
        Flags = flags;

        var now = DateTime.UtcNow;
        if (now < flashUntil && now.Millisecond / 250 % 2 == 0)   // blink 2x a second for 4 seconds
        {
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(1f, 0.8f, 0.2f, 1f));
            pushedColors++;
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 3f);
            pushedVars++;
        }
    }

    public override void PostDraw()
    {
        if (pushedColors > 0) ImGui.PopStyleColor(pushedColors);
        if (pushedVars > 0) ImGui.PopStyleVar(pushedVars);
        pushedColors = 0;
        pushedVars = 0;
    }

    public override void Draw()
    {
        var now = DateTime.UtcNow;
        var o = timer.Window ?? S.DefaultWindow;

        // The big number.
        var text = TimerDisplay.Text(engine, timer, S, now);
        ImGui.SetWindowFontScale(1.8f);
        if (TimerDisplay.Color(engine, timer, S, now) is { } color) ImGui.TextColored(color, text);
        else ImGui.TextUnformatted(text);
        ImGui.SetWindowFontScale(1f);

        if (o.Compact) return;   // compact = just the number

        ImGui.TextDisabled(StatusLine(now));

        if (S.ShowProgressBar && timer.Type != TimerType.Stopwatch)
            ImGui.ProgressBar((float)engine.Progress(timer, now), new Vector2(-1f, 0f), "");

        // Buttons are useless when clicks pass through, so don't draw them then.
        if (!o.ClickThrough) DrawButtons(now);

        if (timer.Type == TimerType.Stopwatch && timer.LapTotals.Count > 0) DrawLaps();
    }

    private string StatusLine(DateTime now)
    {
        var state = timer.State.ToString().ToLowerInvariant();
        return timer.Type switch
        {
            TimerType.Loop => $"{state}, {engine.CompletedCycles(timer, now)}{(timer.LoopLimit > 0 ? "/" + timer.LoopLimit : "")} runs done",
            TimerType.Stopwatch => timer.LapTotals.Count > 0 ? $"{state}, {timer.LapTotals.Count} laps" : state,
            _ => state,
        };
    }

    private void DrawButtons(DateTime now)
    {
        if (timer.State == TimerState.Running) { if (ImGui.SmallButton("Pause")) Act(engine.Pause(timer, now)); }
        else if (timer.State == TimerState.Paused) { if (ImGui.SmallButton("Resume")) Act(engine.Resume(timer, now)); }
        else if (ImGui.SmallButton("Restart")) Act(engine.Restart(timer, now));

        ImGui.SameLine();
        if (ImGui.SmallButton("Reset")) Act(engine.Reset(timer));

        if (timer.Type == TimerType.Stopwatch && timer.State == TimerState.Running)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Lap")) Act(engine.Lap(timer, now, S.Precision));
        }
    }

    private void Act((bool Ok, string Message) result) => config.Save();

    // LAPS: newest first; the fastest lap is green and the slowest red once there are 3 or more.
    private void DrawLaps()
    {
        var laps = timer.LapTotals;
        var lapTimes = new List<long>(laps.Count);
        for (var i = 0; i < laps.Count; i++) lapTimes.Add(laps[i] - (i > 0 ? laps[i - 1] : 0));

        var best = long.MaxValue;
        var worst = long.MinValue;
        foreach (var t in lapTimes) { best = Math.Min(best, t); worst = Math.Max(worst, t); }

        ImGui.Separator();
        for (var i = laps.Count - 1; i >= 0; i--)
        {
            var line = $"Lap {i + 1}   {TimerFormat.Clock(lapTimes[i], S.Precision, false)}   (total {TimerFormat.Clock(laps[i], S.Precision, false)})";
            if (laps.Count >= 3 && lapTimes[i] == best) ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1f), line);
            else if (laps.Count >= 3 && lapTimes[i] == worst) ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), line);
            else ImGui.TextUnformatted(line);
        }
    }
}
