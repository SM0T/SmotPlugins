// =====================================================================================
// Modules/MarketBoard/MarketBoardModule.cs  -  THE GLUE FOR THIS FEATURE
// Implements IModule. Its job is lifecycle: when turned ON, create the windows and register
// the command; when turned OFF, undo both. It also owns the chat command parsing.
// =====================================================================================

using System;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.MarketBoard;

public sealed class MarketBoardModule : IModule
{
    private const string CommandName = "/smotmb";

    private readonly Configuration config;
    private readonly WindowSystem windows;
    private readonly UniversalisClient client = new();
    private readonly ItemCatalog catalog = new();
    private readonly GroupManager groups;

    private MarketBoardWindow? window;
    private MarketBoardSettingsWindow? settings;
    private WorldDirectory? directory;

    public string Id => "market-board";       // saved in config: NEVER change after release
    public string Name => "Market Board Groups";
    public string Description => "Group items and compare prices with outlier-resistant averages.";

    public MarketBoardModule(Configuration config, WindowSystem windows)
    {
        this.config = config;
        this.windows = windows;
        groups = new GroupManager(config);
    }

    public void Enable()
    {
        directory = new WorldDirectory(config, client);
        window = new MarketBoardWindow(config, client, catalog, groups, OpenSettings);
        settings = new MarketBoardSettingsWindow(config, directory, window.OnMaxRowsChanged, window.RecomputeSummaries);

        windows.AddWindow(window);
        windows.AddWindow(settings);

        Plugin.CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the market board. Also: /smotmb create <name> | delete <name> | settings",
        });
    }

    // Disable must be the exact mirror of Enable. If Enable adds it, Disable removes it.
    public void Disable()
    {
        Plugin.CommandManager.RemoveHandler(CommandName);

        if (settings is not null) { windows.RemoveWindow(settings); settings = null; }
        if (window is not null) { windows.RemoveWindow(window); window.Dispose(); window = null; }
        directory?.Dispose();
        directory = null;
    }

    public void Open()
    {
        if (window is not null) window.IsOpen = true;
    }

    private void OpenSettings()
    {
        if (settings is not null) settings.IsOpen = true;
    }

    // =================================================================================
    // CHAT COMMAND:  /smotmb [subcommand] [arguments]
    // Split the text into the first word (the subcommand) and everything after it (the
    // argument, so group names can contain spaces: /smotmb create Crafting Mats).
    // =================================================================================
    private void OnCommand(string command, string args)
    {
        var text = args.Trim();
        var space = text.IndexOf(' ');
        var sub = (space < 0 ? text : text[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : text[(space + 1)..].Trim();

        switch (sub)
        {
            case "":
                Open();
                break;
            case "create":
                Say(groups.Create(rest).Message);
                break;
            case "delete":
                Say(groups.Delete(rest).Message);
                break;
            case "settings":
                OpenSettings();
                break;
            default:
                Say("Usage: /smotmb  |  /smotmb create <name>  |  /smotmb delete <name>  |  /smotmb settings");
                break;
        }
    }

    // Print a line into the player's chat window.
    private static void Say(string message) => Plugin.ChatGui.Print($"[Smot's Plugins] {message}");

    public void Dispose() => client.Dispose();
}
