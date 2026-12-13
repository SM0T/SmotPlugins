# Smot's Plugins

A hub plugin for FFXIV ([Dalamud](https://dalamud.dev)) that bundles small quality-of-life **modules**. Each module can be switched on or off from the hub window, and a switched-off module costs nothing: no windows, no commands, no network.

Designed and maintained by **smot smot**. The code was **co-written with Claude (Anthropic)**; see [Credits and AI disclosure](#credits-and-ai-disclosure).

## Modules

### Market Board Groups

Look up market prices for whole groups of items at once, using data from [Universalis](https://universalis.app).

- Item groups with a search box, icons and an in-game-style hover tooltip.
- Prices that ignore junk listings (1 gil or 9,999,999,999 gil): average, lowest trusted price, and a confidence score that explains itself.
- Click an item for every current listing plus its recent sales.
- Buyer fee view (what you would really pay), shown with a toggle or by holding a key.
- Gold prices are below what a vendor pays you; orange prices are above what an NPC shop charges.
- Hover an item anywhere in the game and press a hotkey (default Tab) to look it up. Hotkeys can be rebound, including combos like Ctrl+K.
- Click an item's icon to copy its name; the chat shows a real item link.
- "Listen" mode: link items in the Echo channel and they are added to a group.
- Share a group as a one-line code and import other people's.
- Region, data center or world scope; configurable layout; sortable list.

### Timers

Countdowns, stopwatches and repeating loops that survive log-offs and game restarts, with per-timer windows, per-character timers, and chat, toast, sound or flash alerts.

## Commands

| Command | What it does |
|---|---|
| `/smot` | Open the hub (turn modules on or off) |
| `/smotmb` | Open the market board. `/smotmb help` lists everything: `create`, `add`, `delete`, `rename`, `export`, `import`, `listen`, `stop`, `settings` |
| `/smottimer` | Open the timer list. `/smottimer help` lists everything: `start`, `sw`, `loop`, `pause`, `resume`, `reset`, `lap`, `rename`, `list`, `window`, `config` and more |

## Project layout

```
SmotPlugins/                       repo root
├─ SmotPlugins.slnx                solution
├─ PROJECT_NOTES.md                architecture notes and conventions (start here when working on the code)
└─ SmotPlugins/                    the plugin project
   ├─ Plugin.cs                    entry point and Dalamud services
   ├─ Configuration.cs             saved settings (one nested settings object per module)
   ├─ Windows/                     the hub window
   ├─ Shared/                      small helpers every module can use
   └─ Modules/
      ├─ ModuleManager.cs          the module contract and the on/off manager
      ├─ MarketBoard/              UI/, Data/, Logic/
      └─ Timers/                   UI/, Logic/
```

## Building

Requirements: XIVLauncher with FINAL FANTASY XIV and Dalamud installed and run at least once, and the .NET SDK that matches the project (the build uses `Dalamud.NET.Sdk`).

1. Open `SmotPlugins.slnx` in Visual Studio or JetBrains Rider and build. The plugin lands in `SmotPlugins/bin/x64/Debug/`.
2. In game, type `/xlsettings`, open **Experimental**, and add the full path to `SmotPlugins.dll` under **Dev Plugin Locations**.
3. Type `/xlplugins`, go to **Dev Tools > Installed Dev Plugins**, and enable Smot's Plugins.
4. Type `/smot` to open the hub.

Dalamud reads `SmotPlugins/SmotPlugins.json` next to the DLL for the plugin's name and description.

## Notes

- Dalamud plugins are third-party tools that Square Enix does not support. Use them at your own risk.
- Market prices come from Universalis, a community service. The plugin asks for each item at most once every couple of minutes (configurable) and sends only the item ids and the region, data center or world you chose.

## Credits and AI disclosure

- Design, direction, testing and decisions: **smot smot**.
- Code written with **Claude Sonnet 5.5 (Anthropic)**, December 2026. Claude wrote most of the code from smot smot's requirements and feedback; smot smot builds and tests it in game.
- If you submit a plugin to Dalamud's official repository, read their [AI Usage Policy](https://dalamud.dev/plugin-publishing/ai-policy) and disclose your level of AI use.

All participation in this repository is governed by Dalamud's [Code of Conduct](https://dalamud.dev/code-of-conduct).

## License

[AGPL-3.0](LICENSE.md), inherited from the Dalamud plugin template this project started from.
