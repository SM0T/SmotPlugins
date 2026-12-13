// =====================================================================================
// Modules/Timers/UI/TimerListWindow.cs  -  THE MAIN TIMER WINDOW
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
// Opened with /smottimer, or "Open" in the hub. Create timers at the top, manage them below.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using SmotPlugins.Shared;

namespace SmotPlugins.Modules.Timers;

internal sealed class TimerListWindow : Window
{
    private readonly Configuration config;
    private readonly TimerEngine engine;
    private readonly Action sync;                 // "make the windows match the data"
    private readonly Action openSettings;
    private readonly Func<ulong> currentCharacter;

    // The "new timer" form. IDEA: IMMEDIATE-MODE FORM STATE. ImGui forgets everything between
    // frames, so what you've typed has to live in fields of our own.
    private int newType;                // 0 countdown, 1 stopwatch, 2 loop
    private string newDuration = "5m";
    private int newRuns;
    private string newName = "";
    private string status = "";         // result of the last action, shown at the bottom
    private readonly Dictionary<string, string> renameBuffers = new();

    private TimerSettings S => config.Timers;

    public TimerListWindow(Configuration config, TimerEngine engine, Action sync, Action openSettings, Func<ulong> currentCharacter)
        : base("Timers###SmotTimerList")
    {
        this.config = config;
        this.engine = engine;
        this.sync = sync;
        this.openSettings = openSettings;
        this.currentCharacter = currentCharacter;

        Size = new Vector2(470, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var now = DateTime.UtcNow;

        DrawCreateForm(now);
        ImGui.Separator();

        var timers = engine.Timers;
        if (timers.Count == 0) ImGui.TextDisabled("No timers yet. Make one above, or use /smottimer start 5m tea.");

        for (var i = 0; i < timers.Count; i++)
        {
            ImGui.PushID(timers[i].Id);            // ids keep each row's buttons separate
            var deleted = DrawRow(i + 1, timers[i], now);
            ImGui.PopID();
            if (deleted) break;                    // the list changed under us: finish this frame
        }

        ImGui.Spacing();
        if (ImGui.Button("Reset all##resetall")) { engine.ResetAll(); config.Save(); status = "Reset every timer."; }
        ImGui.SameLine();
        if (ImGui.Button("Clear finished##clear"))
        {
            var count = engine.ClearFinished();
            config.Save();
            sync();
            status = count == 0 ? "No finished timers." : $"Dismissed {count} finished timer(s).";
        }
        UiHelpers.HelpMarker("Closes the windows of finished timers. They stay in the list and can be restarted.");
        ImGui.SameLine();
        if (ImGui.Button("Settings##opensettings")) openSettings();

        if (status.Length > 0) UiHelpers.Hint(status);
    }

    private void DrawCreateForm(DateTime now)
    {
        ImGui.TextUnformatted("New timer");

        if (ImGui.RadioButton("Countdown", newType == 0)) newType = 0;
        ImGui.SameLine();
        if (ImGui.RadioButton("Stopwatch", newType == 1)) newType = 1;
        ImGui.SameLine();
        if (ImGui.RadioButton("Loop", newType == 2)) newType = 2;
        UiHelpers.HelpMarker("Countdown: counts down once. Stopwatch: counts up. Loop: a countdown that restarts itself.");

        if (newType != 1)
        {
            ImGui.SetNextItemWidth(120);
            ImGui.InputText("Duration##newdur", ref newDuration, 16);
            UiHelpers.HelpMarker("For example 90s, 5m, 1h30m or 1:30:00.");
        }

        if (newType == 2)
        {
            ImGui.SetNextItemWidth(120);
            ImGui.InputInt("Runs##newruns", ref newRuns);
            if (newRuns < 0) newRuns = 0;
            UiHelpers.HelpMarker("How many times it repeats. 0 means forever.");
        }

        ImGui.SetNextItemWidth(200);
        ImGui.InputText("Name (optional)##newname", ref newName, 40);

        if (ImGui.Button("Start##newtimer")) CreateFromForm(now);
    }

    private void CreateFromForm(DateTime now)
    {
        var duration = TimeSpan.Zero;
        if (newType != 1 && !DurationParser.TryParse(newDuration, out duration, out var error))
        {
            status = error;
            return;
        }

        var type = newType switch { 1 => TimerType.Stopwatch, 2 => TimerType.Loop, _ => TimerType.Countdown };
        var (ok, message, timer) = engine.Create(type, now, duration, newName, newType == 2 ? newRuns : 0);
        if (ok && timer is not null)
        {
            timer.WindowOpen = S.OpenWindowOnCreate;
            config.Save();
            sync();
            newName = "";
        }
        status = message;
    }

    // Returns true if the timer was deleted (so the caller stops looping).
    private bool DrawRow(int number, TimerData t, DateTime now)
    {
        ImGui.TextUnformatted($"{number}. {t.Name}");
        ImGui.SameLine();
        var text = TimerDisplay.Text(engine, t, S, now);
        if (TimerDisplay.Color(engine, t, S, now) is { } color) ImGui.TextColored(color, text);
        else ImGui.TextUnformatted(text);
        ImGui.SameLine();
        ImGui.TextDisabled($"{t.Type.ToString().ToLowerInvariant()}, {t.State.ToString().ToLowerInvariant()}" +
                           (t.Type == TimerType.Loop ? $", {engine.CompletedCycles(t, now)} done" : "") +
                           (t.CharacterId != 0 ? ", one character" : ""));

        if (t.State == TimerState.Running) { if (ImGui.SmallButton("Pause")) Report(engine.Pause(t, now)); }
        else if (t.State == TimerState.Paused) { if (ImGui.SmallButton("Resume")) Report(engine.Resume(t, now)); }
        else ImGui.TextDisabled("done");

        ImGui.SameLine();
        if (ImGui.SmallButton("Reset")) Report(engine.Reset(t));
        ImGui.SameLine();
        if (ImGui.SmallButton("Restart")) Report(engine.Restart(t, now));

        if (t.Type == TimerType.Stopwatch && t.State == TimerState.Running)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Lap")) Report(engine.Lap(t, now, S.Precision));
        }

        ImGui.SameLine();
        if (ImGui.SmallButton(t.WindowOpen ? "Hide window" : "Show window"))
        {
            t.WindowOpen = !t.WindowOpen;
            config.Save();
            sync();
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("Delete"))
        {
            Report(engine.Delete(t));
            renameBuffers.Remove(t.Id);
            sync();
            return true;
        }

        if (ImGui.TreeNode("Options"))
        {
            DrawOptions(t);
            ImGui.TreePop();
        }
        ImGui.Separator();
        return false;
    }

    private void DrawOptions(TimerData t)
    {
        // ---- Rename
        if (!renameBuffers.TryGetValue(t.Id, out var buffer)) buffer = t.Name;
        ImGui.SetNextItemWidth(180);
        ImGui.InputText("##rename", ref buffer, 40);
        renameBuffers[t.Id] = buffer;
        ImGui.SameLine();
        if (ImGui.Button("Rename"))
        {
            var result = engine.Rename(t, buffer);
            if (result.Ok) renameBuffers.Remove(t.Id);
            Report(result);
        }

        // ---- Which character
        var tied = t.CharacterId != 0;
        if (ImGui.Checkbox("This character only", ref tied))
        {
            var me = currentCharacter();
            if (tied && me == 0) status = "Log in to a character first.";
            else { t.CharacterId = tied ? me : 0; config.Save(); }
        }
        UiHelpers.HelpMarker("Off: the timer is shared by all your characters. On: it belongs to the character you're logged in as, and only reacts to that character logging in or off.");

        // ---- Log-off behaviour
        ImGui.TextUnformatted("When I log off or the game closes:");
        if (TimerOptionControls.LogOff(t)) config.Save();

        // ---- Own alerts (null = use the defaults from Settings)
        var ownAlerts = t.Alerts is not null;
        if (ImGui.Checkbox("Use its own alert settings", ref ownAlerts))
        {
            t.Alerts = ownAlerts ? S.DefaultAlerts.Clone() : null;
            config.Save();
        }
        UiHelpers.HelpMarker("Off: uses the default alerts from Settings.");
        if (t.Alerts is not null && TimerOptionControls.Alerts(t.Alerts)) config.Save();

        // ---- Own window behaviour
        var ownWindow = t.Window is not null;
        if (ImGui.Checkbox("Use its own window settings", ref ownWindow))
        {
            t.Window = ownWindow ? S.DefaultWindow.Clone() : null;
            config.Save();
        }
        UiHelpers.HelpMarker("Off: uses the default window behavior from Settings.");
        if (t.Window is not null && TimerOptionControls.Window(t.Window)) config.Save();
    }

    private void Report((bool Ok, string Message) result)
    {
        status = result.Message;
        config.Save();
    }
}
