// =====================================================================================
// Modules/MarketBoard/MarketBoardModule.cs  -  THE GLUE FOR THIS FEATURE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Implements IModule. Its job is lifecycle: when turned ON, create the windows and register
// the command; when turned OFF, undo both. It also owns the chat command parsing.
// =====================================================================================

using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.MarketBoard;

public sealed class MarketBoardModule : IModule
{
    private const string CommandName = "/smotmb";

    private static readonly string[] HelpLines =
    {
        "/smotmb : open the market board",
        "Hover an item in game and press your lookup key (default Tab) to see its prices",
        "/smotmb settings : open the settings",
        "/smotmb create <name> [\"item, item\"] : make a group, optionally filled by item name",
        "/smotmb add <group> \"item, item\" : add items by name",
        "/smotmb delete <name> : delete a group",
        "/smotmb rename <old> > <new> : rename a group",
        "/smotmb listen [group] : add items you link in Echo chat (type /e first). /smotmb stop to finish",
        "/smotmb export [group] : copy a share code for a group to your clipboard",
        "/smotmb import <code> : import a shared group from a share code",
    };

    private readonly Configuration config;
    private readonly WindowSystem windows;
    private readonly UniversalisClient client = new();
    private readonly ItemCatalog catalog = new();
    private readonly GroupManager groups;
    private readonly ChatItemListener listener;

    private MarketBoardWindow? window;
    private MarketBoardSettingsWindow? settings;
    private WorldDirectory? directory;
    private HotkeyService? hotkeys;

    // A command runs outside the UI's draw frame, but the clipboard is an ImGui call, so the
    // command only QUEUES the text and the next draw frame copies it.
    private string? pendingCopy;
    private string pendingCopyMessage = "";

    public string Id => "market-board";       // saved in config: NEVER change after release
    public string Name => "Market Board Groups";
    public string Description => "Group items and compare prices with outlier-resistant averages.";

    public MarketBoardModule(Configuration config, WindowSystem windows)
    {
        this.config = config;
        this.windows = windows;
        groups = new GroupManager(config, catalog);
        listener = new ChatItemListener(groups, catalog, Say);
    }

    public void Enable()
    {
        directory = new WorldDirectory(config, client);
        hotkeys = new HotkeyService(config, OnLookup);
        window = new MarketBoardWindow(config, client, catalog, groups, listener, hotkeys, OpenSettings);
        settings = new MarketBoardSettingsWindow(config, directory, hotkeys, window.OnLayoutChanged, window.RecomputeSummaries);

        windows.AddWindow(window);
        windows.AddWindow(settings);
        Plugin.PluginInterface.UiBuilder.Draw += DrainClipboard;
        Plugin.PluginInterface.UiBuilder.Draw += hotkeys.Tick;      // watch the keyboard once per frame

        Plugin.CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the market board. Type /smotmb help for all commands.",
        });
    }

    // Disable must be the exact mirror of Enable. If Enable adds it, Disable removes it.
    public void Disable()
    {
        Plugin.CommandManager.RemoveHandler(CommandName);
        Plugin.PluginInterface.UiBuilder.Draw -= DrainClipboard;
        if (hotkeys is not null) Plugin.PluginInterface.UiBuilder.Draw -= hotkeys.Tick;
        hotkeys = null;
        listener.Stop();                       // unsubscribe from chat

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
    // The first word is the subcommand; everything after it is the argument, so group names can
    // contain spaces:  /smotmb create Crafting Mats "iron ore, copper ore"
    // =================================================================================
    private void OnCommand(string command, string args)
    {
        var text = args.Trim();
        var space = text.IndexOf(' ');
        var sub = (space < 0 ? text : text[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : text[(space + 1)..].Trim();

        // Each case has its own braces so its variables stay private to it.
        switch (sub)
        {
            case "":
                Open();
                break;

            case "help":
                foreach (var line in HelpLines) Say(line);
                break;

            case "settings":
                OpenSettings();
                break;

            case "create":
            {
                SplitNameAndItems(rest, out var name, out var itemText);
                var (ok, message) = groups.Create(name);
                if (!ok) { Say(message); break; }

                var group = groups.Get(name)!;
                Say(itemText.Length > 0 ? $"{message} {AddNames(group, itemText)}" : message);
                break;
            }

            case "add":
            {
                SplitNameAndItems(rest, out var name, out var itemText);
                var group = groups.Get(name);
                if (group is null) Say($"No group named \"{name}\".");
                else if (itemText.Length == 0) Say("Usage: /smotmb add <group> \"item, item\"");
                else Say(AddNames(group, itemText));
                break;
            }

            case "delete":
                Say(groups.Delete(rest).Message);
                break;

            case "rename":
            {
                // "old name > new name": the > separator lets both names contain spaces.
                var parts = rest.Split('>', 2, StringSplitOptions.TrimEntries);
                Say(parts.Length == 2 ? groups.Rename(parts[0], parts[1]).Message
                                      : "Usage: /smotmb rename <old name> > <new name>");
                break;
            }

            case "export":
            {
                var group = rest.Length == 0 ? groups.Selected : groups.Get(rest);
                if (group is null)
                {
                    Say(rest.Length == 0 ? "No group selected." : $"No group named \"{rest}\".");
                    break;
                }

                pendingCopy = GroupShare.Export(group);
                pendingCopyMessage = $"Share code for \"{group.Name}\" copied to your clipboard ({pendingCopy.Length} characters)." +
                    (pendingCopy.Length > 400 ? " That may be too long to paste into the chat box; use Import from clipboard in the window." : "");
                break;
            }

            case "import":
                Say(groups.Import(rest).Message);
                break;

            case "listen":
            {
                // /smotmb listen        -> the group currently selected in the window
                // /smotmb listen Food   -> that group (created first if it doesn't exist)
                ItemGroup? group;
                if (rest.Length == 0) group = groups.Selected;
                else
                {
                    group = groups.Get(rest);
                    if (group is null) { Say(groups.Create(rest).Message); group = groups.Get(rest); }
                }

                if (group is null) { Say("No group yet. Use /smotmb listen <new group name>."); break; }

                listener.Start(group);
                Say($"Listening: items you link in the ECHO channel go into \"{group.Name}\". " +
                    "Type /e first so nothing is said to other players. /smotmb stop to finish.");
                break;
            }

            case "stop":
                if (listener.IsListening) { listener.Stop(); Say("Stopped listening."); }
                else Say("Not listening.");
                break;

            default:
                Say("Unknown command. Type /smotmb help for the list.");
                break;
        }
    }

    // Splits  Crafting Mats "iron ore, copper ore"  into the name and the text inside the quotes.
    // No quotes means it's all name. A missing closing quote is forgiven.
    private static void SplitNameAndItems(string rest, out string name, out string items)
    {
        var open = rest.IndexOf('"');
        if (open < 0) { name = rest.Trim(); items = ""; return; }

        name = rest[..open].Trim();
        var close = rest.LastIndexOf('"');
        items = close > open ? rest[(open + 1)..close] : rest[(open + 1)..];
    }

    private string AddNames(ItemGroup group, string itemText)
    {
        var (added, problems) = groups.AddByNames(group, itemText);
        var text = $"Added {added} item{(added == 1 ? "" : "s")}.";
        return problems.Count > 0 ? $"{text} Problems: {string.Join(" ", problems)}" : text;
    }

    // The lookup hotkey was pressed over an item in the game.
    private void OnLookup(uint id)
    {
        if (window is null) return;
        if (!catalog.Contains(id))
        {
            Say("That item can't be sold on the market board.");
            return;
        }
        window.QuickLook(id);
    }

    // Runs every draw frame; does nothing unless an export is waiting.
    private void DrainClipboard()
    {
        if (pendingCopy is null) return;
        ImGui.SetClipboardText(pendingCopy);
        pendingCopy = null;
        Say(pendingCopyMessage);
    }

    // Print a line into the player's chat window.
    private static void Say(string message) => Plugin.ChatGui.Print($"{ChatItemListener.OwnPrefix} {message}");

    public void Dispose()
    {
        listener.Dispose();
        client.Dispose();
    }
}
