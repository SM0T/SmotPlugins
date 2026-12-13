// =====================================================================================
// Modules/Timers/UI/TimerWindowManager.cs  -  OWNS EVERY TIMER WINDOW
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Implements ITimerWindows (the small interface TimerModule talks to). It owns the list window,
// the settings window, and one TimerWindow per timer that has its window open.
//
// IDEA: "DIRTY FLAG" INSTEAD OF DOING IT NOW. Windows ask for a sync from inside their own
// Draw(), and adding/removing windows while the window system is mid-draw is asking for
// trouble. So Sync() only marks the windows "dirty", and the real work happens on the next
// frame update, safely between draws.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace SmotPlugins.Modules.Timers;

internal sealed class TimerWindowManager : ITimerWindows
{
    private readonly Configuration config;
    private readonly WindowSystem windowSystem;
    private readonly TimerEngine engine;
    private readonly TimerListWindow list;
    private readonly TimerSettingsWindow settings;
    private readonly Dictionary<string, TimerWindow> timerWindows = new();
    private readonly HashSet<string> pendingFlash = new();
    private bool dirty = true;

    public TimerWindowManager(Configuration config, WindowSystem windowSystem, TimerEngine engine,
        Func<ulong> currentCharacter, Action testSound)
    {
        this.config = config;
        this.windowSystem = windowSystem;
        this.engine = engine;

        list = new TimerListWindow(config, engine, Sync, ToggleSettings, currentCharacter);
        settings = new TimerSettingsWindow(config, testSound, ApplyUiHide);
        windowSystem.AddWindow(list);
        windowSystem.AddWindow(settings);

        ApplyUiHide();
        Plugin.Framework.Update += OnFrame;
    }

    public void OpenMain() => list.IsOpen = true;
    public void ToggleMain() => list.Toggle();
    public void ToggleSettings() => settings.Toggle();
    public void Sync() => dirty = true;

    // The Flash alert: make sure the timer's window is open, then blink it.
    public void Flash(TimerData timer)
    {
        if (!timer.WindowOpen)
        {
            timer.WindowOpen = true;
            config.Save();
        }
        pendingFlash.Add(timer.Id);
        dirty = true;
    }

    private void OnFrame(IFramework framework)
    {
        if (!dirty && pendingFlash.Count == 0) return;
        dirty = false;

        // Windows whose timer was deleted.
        foreach (var id in timerWindows.Keys.ToList())
        {
            if (engine.Timers.All(t => t.Id != id)) RemoveWindow(id);
        }

        foreach (var t in engine.Timers)
        {
            if (t.WindowOpen)
            {
                if (!timerWindows.TryGetValue(t.Id, out var window))
                {
                    window = new TimerWindow(t, engine, config, Sync);
                    timerWindows[t.Id] = window;
                    windowSystem.AddWindow(window);
                }
                window.IsOpen = true;
            }
            else if (timerWindows.ContainsKey(t.Id))
            {
                RemoveWindow(t.Id);
            }
        }

        foreach (var id in pendingFlash.ToList())
        {
            if (timerWindows.TryGetValue(id, out var window)) { window.Flash(); pendingFlash.Remove(id); }
            else if (engine.Timers.All(t => t.Id != id)) pendingFlash.Remove(id);   // timer is gone
        }
    }

    private void RemoveWindow(string id)
    {
        if (!timerWindows.Remove(id, out var window)) return;
        windowSystem.RemoveWindow(window);
    }

    // IDEA: THIS IS PLUGIN-WIDE. The game hides plugin windows during cutscenes/GPose/hide-UI per
    // PLUGIN, not per window, so this setting affects every smot plugins window. The checkbox's
    // tooltip says so.
    private void ApplyUiHide() => SetUiHide(config.Timers.KeepVisibleWhenUiHidden);

    private static void SetUiHide(bool keepVisible)
    {
        var ui = Plugin.PluginInterface.UiBuilder;
        ui.DisableUserUiHide = keepVisible;
        ui.DisableCutsceneUiHide = keepVisible;
        ui.DisableGposeUiHide = keepVisible;
    }

    public void Dispose()
    {
        Plugin.Framework.Update -= OnFrame;
        SetUiHide(false);   // hand the plugin back to normal behavior

        windowSystem.RemoveWindow(list);
        windowSystem.RemoveWindow(settings);
        foreach (var window in timerWindows.Values) windowSystem.RemoveWindow(window);
        timerWindows.Clear();
    }
}
