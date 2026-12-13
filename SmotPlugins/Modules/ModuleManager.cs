// =====================================================================================
// Modules/ModuleManager.cs  -  THE "PLUGIN INSIDE A PLUGIN" SYSTEM
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Two things live here: the IModule contract, and the manager that starts/stops modules.
// This is a tiny version of how big systems do extensibility (VS Code extensions, browser
// add-ons, game mods): a host defines a small contract, and features implement it.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace SmotPlugins.Modules;

// IDEA: THE CONTRACT. The hub only knows this interface, never a concrete module. That's
// the "D" in SOLID (depend on abstractions). Payoff: you can write module #5 without
// editing any code that handles modules #1-4. Keep contracts SMALL; every method you add
// is a method every future module must implement.
public interface IModule : IDisposable
{
    string Id { get; }            // stable key for saving settings: never rename after release!
    string Name { get; }          // shown in the hub
    string Description { get; }   // one-liner shown under the checkbox

    void Enable();                // create windows, register commands, subscribe to events
    void Disable();               // undo EXACTLY what Enable did
    void Open();                  // bring the module's main window to the front
}

public sealed class ModuleManager : IDisposable
{
    private readonly Configuration config;
    private readonly List<IModule> modules = new();
    private readonly HashSet<string> running = new();                 // ids currently enabled
    private readonly Dictionary<string, string> errors = new();       // id -> last failure text

    public ModuleManager(Configuration config) => this.config = config;

    public IReadOnlyList<IModule> Modules => modules;

    public bool IsEnabled(IModule m) => config.EnabledModules.TryGetValue(m.Id, out var on) && on;
    public bool IsRunning(IModule m) => running.Contains(m.Id);
    public string? GetError(IModule m) => errors.GetValueOrDefault(m.Id);

    public void Register(IModule module)
    {
        modules.Add(module);
        // Restore last session's state: if the user left it on, start it now.
        if (IsEnabled(module)) Start(module);
    }

    public void SetEnabled(IModule module, bool on)
    {
        config.EnabledModules[module.Id] = on;
        config.Save();                       // persist immediately; don't wait for shutdown
        if (on) Start(module); else Stop(module);
    }

    // IDEA: FAULT ISOLATION. A bug in one module must not take down the hub or the others.
    // So every call into module code is wrapped in try/catch, the error is recorded and shown
    // in the UI, and everything else keeps running. Same idea as OS processes, browser tabs
    // and microservices: failures stay inside a boundary.
    private void Start(IModule module)
    {
        if (running.Contains(module.Id)) return;    // IDEMPOTENT: calling twice is harmless
        try
        {
            module.Enable();
            running.Add(module.Id);
            errors.Remove(module.Id);
        }
        catch (Exception ex)
        {
            errors[module.Id] = ex.Message;
            Plugin.Log.Error(ex, "Module {Id} failed to enable", module.Id);
            TryDisable(module);      // clean up any half-finished setup
        }
    }

    private void Stop(IModule module)
    {
        if (!running.Remove(module.Id)) return;
        TryDisable(module);
    }

    private static void TryDisable(IModule module)
    {
        try { module.Disable(); }
        catch (Exception ex) { Plugin.Log.Error(ex, "Module {Id} failed to disable", module.Id); }
    }

    public void Dispose()
    {
        // Stop everything but do NOT touch config: "disabled by shutdown" must not be saved as
        // "disabled by the user", or the user's modules would all be off next launch.
        foreach (var m in modules)
        {
            if (running.Contains(m.Id)) TryDisable(m);
            try { m.Dispose(); } catch (Exception ex) { Plugin.Log.Error(ex, "Dispose failed for {Id}", m.Id); }
        }
        running.Clear();
        modules.Clear();
    }
}
