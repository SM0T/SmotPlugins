// =====================================================================================
// Modules/Timers/UI/TimerSettingsWindow.cs  -  SETTINGS FOR THE TIMER MODULE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
// Opened from the "Settings" button in the timer list or with /smottimer config.
// Same pattern as MarketBoardSettingsWindow: sliders save when the drag ENDS, checkboxes
// save instantly, and anything the rest of the plugin must react to is a callback.
// =====================================================================================

using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using SmotPlugins.Shared;

namespace SmotPlugins.Modules.Timers;

internal sealed class TimerSettingsWindow : Window
{
    private static readonly (TimePrecision Value, string Label)[] Precisions =
    {
        (TimePrecision.Seconds, "hh:mm:ss"),
        (TimePrecision.Deciseconds, "hh:mm:ss.d"),
        (TimePrecision.Centiseconds, "hh:mm:ss.cc"),
        (TimePrecision.Milliseconds, "hh:mm:ss.mmm"),
    };

    private readonly Configuration config;
    private readonly Action testSound;
    private readonly Action uiHideChanged;

    private TimerSettings S => config.Timers;

    public TimerSettingsWindow(Configuration config, Action testSound, Action uiHideChanged)
        : base("Timer Settings###SmotTimerSettings")
    {
        this.config = config;
        this.testSound = testSound;
        this.uiHideChanged = uiHideChanged;

        Size = new Vector2(500, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        // ---- General ---------------------------------------------------------------
        ImGui.TextUnformatted("General");
        ImGui.Separator();

        var max = S.MaxTimers;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt("Max timers##maxtimers", ref max, 1, TimerEngine.HardMaxTimers, "%d")) S.MaxTimers = max;
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
        UiHelpers.HelpMarker($"How many timers you can have at once (up to {TimerEngine.HardMaxTimers}). Lowering it never deletes timers you already have.");

        Save(UiHelpers.Check("Alert on login about timers that finished while I was away##loginalert", S.AlertOnLogin, v => S.AlertOnLogin = v,
            "When you log in, you get ONE message per timer (a loop that ran 314 times says so once)."));
        Save(UiHelpers.Check("New timers open their own window##openoncreate", S.OpenWindowOnCreate, v => S.OpenWindowOnCreate = v));
        Save(UiHelpers.Check("Ask before deleteall##confirmdeleteall", S.ConfirmDeleteAll, v => S.ConfirmDeleteAll = v,
            "/smottimer deleteall then needs 'confirm' typed after it."));

        if (UiHelpers.Check("Keep timer windows visible when the game hides its UI##keepvisible", S.KeepVisibleWhenUiHidden,
                v => S.KeepVisibleWhenUiHidden = v,
                "Cutscenes, GPose and the hide-UI key normally hide plugin windows. This is plugin-wide: it applies to ALL of smot's plugins' windows, not just timers."))
        {
            config.Save();
            uiHideChanged();
        }

        // ---- Display ---------------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Display");
        ImGui.Separator();

        ImGui.TextUnformatted("Time format");
        UiHelpers.HelpMarker("Extra digits: d = tenths, cc = hundredths, mmm = thousandths of a second. The game only redraws about 60 times a second, so milliseconds mostly flicker.");
        foreach (var (value, label) in Precisions)
        {
            if (ImGui.RadioButton($"{label}##prec{(int)value}", S.Precision == value))
            {
                S.Precision = value;
                config.Save();
            }
        }

        Save(UiHelpers.Check("Show a progress bar on countdowns and loops##progress", S.ShowProgressBar, v => S.ShowProgressBar = v));
        Save(UiHelpers.Check("Change color near zero and when finished##colorchange", S.ColorChange, v => S.ColorChange = v));

        if (S.ColorChange)
        {
            var seconds = S.ColorThresholdSeconds;
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderInt("Warn in the last##warnsecs", ref seconds, 1, 600, "%d s")) S.ColorThresholdSeconds = seconds;
            if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();

            ColorPicker("Warning color##warncolor", S.WarningColor, c => S.WarningColor = c);
            ColorPicker("Finished color##donecolor", S.FinishedColor, c => S.FinishedColor = c);
        }

        // ---- Default alerts --------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Default alerts");
        ImGui.Separator();
        UiHelpers.Hint("What happens when a timer finishes. Each timer can override this in its Options.");
        Save(TimerOptionControls.Alerts(S.DefaultAlerts));

        var sound = (int)S.AlertSound;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt("Alert sound##soundid", ref sound, 1, 16, "%d")) S.AlertSound = (uint)sound;
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
        UiHelpers.HelpMarker("Which game chat sound effect plays (<se.1> to <se.16>).");
        ImGui.SameLine();
        if (ImGui.Button("Test##testsound")) testSound();

        // ---- Default window behaviour ----------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Default window behavior");
        ImGui.Separator();
        UiHelpers.Hint("How timer windows behave. Each timer can override this in its Options.");
        Save(TimerOptionControls.Window(S.DefaultWindow));
    }

    private void Save(bool changed)
    {
        if (changed) config.Save();
    }

    // Colors are stored as one packed number (ImGui's A-B-G-R), the picker works in 0..1 floats.
    private void ColorPicker(string label, uint current, Action<uint> set)
    {
        var color = ImGui.ColorConvertU32ToFloat4(current);
        ImGui.SetNextItemWidth(200);
        if (ImGui.ColorEdit4(label, ref color)) set(ImGui.ColorConvertFloat4ToU32(color));
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
    }
}
