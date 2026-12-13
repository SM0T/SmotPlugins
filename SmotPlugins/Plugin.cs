// Smot's Plugins - a hub of toggleable FFXIV (Dalamud) modules.
// Designed and maintained by Smot Smot.
// Code co-written with Claude Sonnet 5.5 (Anthropic), December 2026.

// =====================================================================================
// Plugin.cs  -  THE ENTRY POINT
// Dalamud finds the one class implementing IDalamudPlugin, constructs it, and calls
// Dispose() when the plugin unloads. Everything else in this project hangs off this class.
//
// This plugin is a "HUB": it does almost nothing itself. It owns a ModuleManager, and each
// feature (market board, future ones) is a module that can be switched on/off at runtime.
// =====================================================================================

using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using SmotPlugins.Modules;
using SmotPlugins.Modules.MarketBoard;
using SmotPlugins.Modules.Timers;

namespace SmotPlugins;

public sealed class Plugin : IDalamudPlugin
{
    // ---- Dalamud services ------------------------------------------------------------
    // IDEA: DEPENDENCY INJECTION. You never `new` these. Dalamud sees [PluginService] and fills
    // the property with the real implementation before the constructor runs. The same pattern
    // powers ASP.NET (the API): you ask for an interface, the framework hands you an instance.
    // Why interfaces (ICommandManager, not CommandManager)? So the host can change internals
    // without breaking you, and so tests can pass fakes. Very common backend idea.
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IKeyState KeyState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;

    private const string HubCommand = "/smot";

    // ---- Our own long-lived objects --------------------------------------------------
    public Configuration Config { get; }

    // A WindowSystem is Dalamud's "manager of ImGui windows". Add windows to it, and ONE
    // call to Windows.Draw() each frame draws every open window. The string is a namespace
    // so our window IDs can't collide with other plugins' windows.
    public WindowSystem Windows { get; } = new("SmotPlugins");

    private readonly ModuleManager modules;
    private readonly HubWindow hub;

    public Plugin()
    {
        // 1) Load saved settings (or create defaults on first run).
        Config = Configuration.Load();

        // 2) Build the module system. IDEA: "composition root". This constructor is the ONE
        // place that knows which modules exist and how to build them. Modules receive what
        // they need through their constructors (hand-rolled dependency injection), so they
        // never reach into global state. Adding a module = one new line here.
        modules = new ModuleManager(Config);
        modules.Register(new MarketBoardModule(Config, Windows));
        modules.Register(new TimerModule(Config, Windows));
        // modules.Register(new SomeFutureModule(Config, Windows));   <- future plugins go here

        // 3) The hub window lists every module with an on/off checkbox.
        hub = new HubWindow(modules);
        Windows.AddWindow(hub);

        // 4) Hook into Dalamud's per-frame UI loop. Draw runs every rendered frame (60+ times
        // a second), so Draw code must be cheap and must never block (no network calls in it!).
        PluginInterface.UiBuilder.Draw += Windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += hub.Toggle;    // "Open" button in plugin installer
        PluginInterface.UiBuilder.OpenConfigUi += hub.Toggle;  // gear icon in plugin installer

        // 5) Chat command: typing /smot toggles the hub.
        CommandManager.AddHandler(HubCommand, new CommandInfo(OnHubCommand)
        {
            HelpMessage = "Open smot's plugins hub (turn modules on/off).",
        });
    }

    private void OnHubCommand(string command, string args) => hub.Toggle();

    // IDEA: the RAII-style rule of plugin dev: whatever the constructor subscribes to,
    // Dispose must unsubscribe. A forgotten `-=` leaves a dead plugin's code being called
    // by the game every frame -> crashes. Mirror every += / AddHandler here, in reverse order.
    public void Dispose()
    {
        CommandManager.RemoveHandler(HubCommand);
        PluginInterface.UiBuilder.OpenConfigUi -= hub.Toggle;
        PluginInterface.UiBuilder.OpenMainUi -= hub.Toggle;
        PluginInterface.UiBuilder.Draw -= Windows.Draw;

        modules.Dispose();          // disables + disposes every module (removes their windows/commands)
        Windows.RemoveAllWindows();
    }
}
