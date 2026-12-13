# Smot's Plugins: project brief

*Written December 2026 (Dalamud API 15). Paste this at the start of a new chat, then paste only the files the task touches plus any build error text. Update the "Status" section as things get tested.*

## 1. What this is

A **Dalamud plugin for FFXIV** (C#, .NET, ImGui UI). The plugin is a **hub** that hosts independent **modules**, each switchable on/off at runtime. Two modules exist: **Market Board Groups** (looks up prices from the community API **Universalis** for user-defined groups of items) and **Timers** (countdowns, stopwatches and loops that survive restarts; section 4b).

- Author/maintainer: **smot smot** (in-game name). Code co-written with Claude (Anthropic).
- Not decided whether it will be released. If it ever goes to Dalamud's *official* plugin repo, that repo has an AI usage policy (disclosure + the author must understand and test the code); a public GitHub or custom repo has no such rule.
- Chat commands: `/smot` (hub), `/smotmb` (market board, see section 5), `/smottimer` (timers).
- Project/build: `Dalamud.NET.Sdk/15.0.0`, ImGui via `using Dalamud.Bindings.ImGui;`, game data via `Lumina.Excel.Sheets`, HTTP via `HttpClient` + `System.Text.Json`. No extra NuGet packages.

## 2. Folder structure

```
SmotPlugins/                         (repo root: SmotPlugins.slnx, README.md, LICENSE.md, .gitignore, PROJECT_NOTES.md)
└─ SmotPlugins/                      (project folder)
   ├─ SmotPlugins.csproj             SDK reference + version/description; keep the SDK line (Dalamud.NET.Sdk/15.0.0)
   ├─ SmotPlugins.json               Dalamud manifest (name, author, description, tags, repo URL)
   ├─ Plugin.cs                      Entry point: injects Dalamud services, builds config/modules/hub window, registers /smot
   ├─ Configuration.cs               Hub-level saved settings: module on/off flags and one nested settings object per module
   ├─ Windows/
   │  └─ HubWindow.cs                The /smot window: a checkbox per module + Open button + module error text
   ├─ Shared/
   │  └─ UiHelpers.cs                Reusable ImGui pieces: (?) help markers, wrapped grey hint text, a property-friendly checkbox
   └─ Modules/
      ├─ ModuleManager.cs            IModule contract + manager that enables/disables modules with fault isolation
      ├─ MarketBoard/
      │  ├─ MarketBoardModule.cs     Module lifecycle (create/remove windows, commands, hooks) and /smotmb command parsing
      │  ├─ MarketBoardSettings.cs   Saved classes: MarketBoardSettings, ItemGroup, DataCenterEntry, KeyBinding (namespace SmotPlugins)
      │  ├─ UI/
      │  │  ├─ MarketBoardWindow.cs           Main window part 1: state, constructor, window sizing, layout math, Draw()
      │  │  ├─ MarketBoardWindow.Toolbar.cs   Group dropdown (with delete), Refresh, Settings, Reset sort, status line
      │  │  ├─ MarketBoardWindow.List.cs      The item list: rows, clickable column sorting, X remove buttons
      │  │  ├─ MarketBoardWindow.Detail.cs    One item: listings table (top) and recent sales table (bottom slot)
      │  │  ├─ MarketBoardWindow.Edit.cs      Edit area: create/rename, export/import, item search and results
      │  │  ├─ MarketBoardWindow.Items.cs     Icons, hover tooltip, PriceColor rule, copy-name-and-echo-link
      │  │  ├─ MarketBoardWindow.Refresh.cs   Background fetch, cooldown, merging into the cache
      │  │  └─ MarketBoardSettingsWindow.cs   Settings: scope dropdowns, layout sliders, outlier range, cooldown, hotkey rebinding
      │  ├─ Data/
      │  │  ├─ UniversalisClient.cs    HTTP + JSON for Universalis (listings, sales, region/DC/world lists)
      │  │  ├─ MarketCache.cs          The cache records: ItemData (snapshot + summary + fetch time) and MarketCache (scope + items)
      │  │  ├─ ItemCatalog.cs          Item names/icons/tooltip info/NPC shop prices from game data (Lumina), plus name search
      │  │  ├─ WorldDirectory.cs       Loads and caches the region > data center > world lists for the settings dropdowns
      │  │  ├─ GroupManager.cs         Create/rename/delete groups, add items, import: one home for every group edit
      │  │  └─ ItemIds.cs              Tiny helper that strips the HQ/collectable flag off game item ids
      │  └─ Logic/
      │     ├─ MarketStats.cs          Pure math: outlier filter, averages, confidence; also the Listing/Sale/MarketSnapshot records
      │     ├─ FriendlyError.cs        Turns exceptions into plain-English messages for the red error line
      │     ├─ GroupShare.cs           Export/import of a group as a one-line share code
      │     ├─ ChatItemListener.cs     "Listen" mode: items linked in Echo chat are added to a group
      │     └─ HotkeyService.cs        Per-frame keyboard polling: lookup hotkey, hold-for-fee key, and "press a key" rebinding
      └─ Timers/                       (written in a separate chat; each file's header explains it)
         ├─ TimerModule.cs             Module lifecycle, /smottimer commands, login/log-off handling, alerts (chat/toast/sound/flash)
         ├─ TimerSettings.cs           Saved classes for the module (namespace SmotPlugins)
         ├─ Logic/
         │  ├─ TimerEngine.cs          All timer rules as a pure class that is told what time it is (no game access)
         │  ├─ TimerModels.cs          TimerData, TimerType, TimerState, alert option records
         │  ├─ TimerFormat.cs          Clock text ("1:30.5") and "5 min ago" formatting
         │  ├─ DurationParser.cs       Parses 5m, 90s, 1h30m, 1:30:00 into a TimeSpan
         │  ├─ CommandParsing.cs       Splits chat command text (first word, quotes, "a > b" renames)
         │  └─ HeartbeatFile.cs        "Last seen alive" file used to catch up after the game closed or crashed
         └─ UI/
            ├─ ITimerWindows.cs        Small interface the module uses for all its windows (+ a do-nothing version used when disabled)
            ├─ TimerWindowManager.cs   Owns the list window and the per-timer windows
            ├─ TimerListWindow.cs      The /smottimer list: create, edit and per-timer options
            ├─ TimerWindow.cs          One timer's own window
            ├─ TimerSettingsWindow.cs  Timer settings (defaults, alerts, display)
            └─ TimerUiParts.cs         Shared pieces of the timer UI
```

Folders are for humans only: the compiler ignores them (all files share a namespace per module, see section 3). `MarketBoardWindow` is ONE class split across several `partial` files by topic, so a change to (say) the detail view only needs `MarketBoardWindow.Detail.cs`, not the whole window.

### Which files to ask for

| Task | Files needed |
|---|---|
| List, sorting, remove buttons | `MarketBoardWindow.List.cs` (+ `MarketBoardWindow.cs` if it touches shared state) |
| One item's details / recent sales | `MarketBoardWindow.Detail.cs` |
| Toolbar, group dropdown, status line | `MarketBoardWindow.Toolbar.cs` |
| Edit area, search, rename/import/export buttons | `MarketBoardWindow.Edit.cs` |
| Icons, tooltip, colors, copy | `MarketBoardWindow.Items.cs` |
| Refresh/fetch behavior, cooldown, cache merging | `MarketBoardWindow.Refresh.cs`, `MarketCache.cs` |
| Window size, layout math, fields, Draw order | `MarketBoardWindow.cs` |
| A new setting | `MarketBoardSettings.cs` + `MarketBoardSettingsWindow.cs` (+ wherever it's used) |
| Price math, outliers, confidence | `MarketStats.cs` |
| API/fetch/parsing problems | `UniversalisClient.cs`, `FriendlyError.cs` |
| Item names, icons, tooltip data, search, NPC prices | `ItemCatalog.cs` |
| Commands, hotkeys, listen mode | `MarketBoardModule.cs`, `HotkeyService.cs`, `ChatItemListener.cs` |
| Groups: rename, import/export | `GroupManager.cs`, `GroupShare.cs` |
| A new module | `ModuleManager.cs`, `Plugin.cs`, `Configuration.cs` (the Timers module is a complete small example) |
| Timer behavior | `TimerEngine.cs` (rules), `TimerModule.cs` (commands/alerts), the UI file named in the question |
| Build errors | the file named in the error + the error text |

## 3. Architecture and conventions

- **Hub + modules.** `IModule` (Id, Name, Description, Enable, Disable, Open). `ModuleManager` enables/disables modules, saves the on/off flag in `Configuration.EnabledModules`, and wraps every module call in try/catch so one bad module can't take down the others. Adding a module = a new folder under `Modules/`, implement `IModule`, one `Register(...)` line in `Plugin.cs`, and a nested settings object in `Configuration`.
- **Disable mirrors Enable.** Whatever `Enable()` adds (windows, commands, event hooks), `Disable()` removes. `Plugin.Dispose()` mirrors the constructor.
- **Namespaces:** `SmotPlugins` (root files, config classes), `SmotPlugins.Modules`, `SmotPlugins.Modules.MarketBoard` (all market files, whatever folder they sit in).
- **Never rename after release:** the module id string (`"market-board"`), and the config classes/namespace (Dalamud is believed to store type names in the saved JSON, so renaming could break saves). Adding config properties is safe; they fall back to their initializers.
- **Dalamud services** are static `[PluginService]` properties on `Plugin`: `PluginInterface, CommandManager, DataManager, Log, TextureProvider, ChatGui, KeyState, GameGui`.
- **Threading:** network work runs in `Task.Run`; results go back by building a complete new immutable object and assigning it to a `volatile` field (atomic swap). UI code and game events run on the main thread. Never call the network from `Draw()`.
- **Credits:** every `.cs` file's header block carries `Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.`; keep that line when adding or replacing files.
- **Code style requested by the owner:** heavily commented; "IDEA:" comments explain general programming/gaming/backend concepts; say where code goes in a file; deliver changes in batches.

## 4. How the Market Board module works

**Data flow.** Refresh builds a list of item ids (selected group + the quick-look item), skips items fetched less than `RefreshCooldownSeconds` ago, fetches the rest from Universalis in batches of 100 (`?listings=40&entries=20`), and merges them into a **per-item cache** tagged with the scope it came from (`MarketCache(Scope, Items)`). Summaries are recomputed from stored snapshots (no new requests) when the outlier setting changes and once a minute (so the freshness score decays). Items Universalis returns nothing for are cached as empty ("no listings").

**Scope.** `ResolveScope()` = World if set, else DataCenter if set, else Region (default North-America). Dropdown lists come from Universalis `/worlds` + `/data-centers`, cached in the config for 30 days.

**Price math** (`MarketStats.Summarize`). Median and MAD in log10 space. A listing is an outlier if it's farther from the median than `max(log10(OutlierRange), 2.5 x MAD)` (default range 4x). Outputs: average of trusted listings, lowest trusted, nearest-to-average, outlier list, and a 0-100 confidence from five signals: sample size (0.30), freshness with a 48 h half-life (0.25), consistency/CV (0.20), price floor = lowest/average (0.15), cleanliness = trusted/total (0.10). Labels: High >= 75, Medium >= 45, else Low.

**Buyer fee.** Universalis sends a per-listing `tax` (the buyer fee for the stack). `Listing.CostPerUnit = (price x qty + tax) / qty`; if the field is missing it estimates 5%. Only the detail buy table can show fee-inclusive prices; the list and averages always show listed prices.

**Colors (one function, `PriceColor`):** gold = below the vendor buy-back price (`PriceLow`); orange = above the NPC shop price (`PriceMid`, only for items found in gil shops); red = outlier; white = normal. Colors always follow the number shown (so fee mode can turn a gold row white).

**UI layout principle: nothing may jump.**
- **Item list** (`ListRows` high, fixed): columns Item (icon + name), Average, Lowest trusted, Confidence, and an X remove button. Clickable column titles sort (ascending, descending, back to original order; "Reset sort" button); no-data rows always sink. Icon click copies the name to the clipboard and echoes a chat line with a real item link; name click opens details; right-click on the name also copies.
- **Detail view:** top half = stats + listings table (radio: listed price / with buyer fee; holding the fee key flips it); the bottom slot, which is normally the edit area, becomes the **recent sales** table at the edit area's measured height. A quick-look item that isn't in the group gets an "Add to group" button.
- **Edit area:** group name box with Create / Rename selected; Export group / Import from clipboard; item search (2+ letters, capped by `MaxSearchResults`, fixed-height scrolling results with Add buttons).
- **Window resize:** when `ListRows` or `EditRows` change, `PreDraw` forces one resize by the height difference, then returns control to the user.
- **Group dropdown:** each row has an "x" that arms (turns red "Delete?") then a second click deletes. Row width is a fixed constant (an old version sized rows from the popup's own width and grew forever).

**Hotkeys** (`HotkeyService`, polled each UI frame via `IKeyState`). Lookup key (default Tab): hover an item in the game and press it; reads `IGameGui.HoveredItem`; opens that item's detail without making a temp group; the key is NOT consumed (Tab still cycles targets). Fee key (default Shift): held = flips fee display. Both are rebindable by "press the next key" capture, supporting combos (Ctrl/Alt/Shift + key) and modifier-only bindings; modifiers must match exactly; Esc cancels; mouse buttons can't be bound.

**Listen mode** (`ChatItemListener`). `/smotmb listen [group]` subscribes to chat while active. Only reacts to the **Echo** channel (private to the player), ignores its own lines (prefix `[Smot's Plugins]`) to avoid a feedback loop, adds linked items to the group, skips duplicates and untradable items, auto-stops after 10 idle minutes. A Stop button shows in the window.

**Share codes.** `SMOTMB1:` + URL-safe base64 of `name\nid,id,id`. Import treats the code as untrusted: size cap 8000 chars, max 300 items, only real tradable ids kept, name sanitized, never overwrites an existing group (adds " (2)").

## 4b. The Timers module (short)

Countdowns, stopwatches and loops that survive log-offs and game restarts. `TimerEngine` holds every rule and is handed the current time (no game access), `TimerModule` talks to the game (commands, login/log-off events, per-frame tick, alerts), and `HeartbeatFile` records "last seen alive" so the engine can apply log-off rules as of the moment the game closed or crashed. Timers can belong to one character or to all; each finished timer can alert by chat, toast, sound and window flash (defaults in settings, overridable per timer); each timer can have its own window. Chat prefix is `[Timers]`. Chat commands: see `/smottimer help`. Saved data lives in `Configuration.Timers` (`TimerSettings.cs`).

## 5. Commands

`/smot` hub. `/smotmb` opens the window. `/smotmb help` prints these. Subcommands: `settings`, `create <name> ["item, item"]`, `add <group> "item, item"` (by exact or unique-partial item name), `delete <name>`, `rename <old> > <new>`, `export [group]` (copies the share code to the clipboard), `import <code>`, `listen [group]`, `stop`.

## 6. Settings (all in `Configuration.MarketBoard`)

Scope (`Region`, `DataCenter`, `World`), `ListRows` (8), `EditRows` (5), `MaxSearchResults` (50), `RefreshCooldownSeconds` (120, min 30 in the UI), `OutlierRange` (4.0), `ShowFees` (false), `LookupHotkeyEnabled` (true), `LookupKey` (Tab), `FeeKey` (Shift), `Groups` (name + item ids), `SelectedGroup`, cached world list + timestamp.

## 7. Error handling

A failed refresh never wipes data: the cache is only replaced after a fully successful fetch, so old numbers stay (their freshness score keeps decaying). Errors show as a red line under the toolbar in plain English (via `FriendlyError.Describe`: timeout, 429 rate limit, 404 bad scope, 5xx server trouble, can't reach Universalis, unexpected format), and the full exception goes to the Dalamud log (`/xllog`). There is no automatic retry; a failure doesn't start the cooldown. Timeouts surface as errors (an old bug swallowed them; fixed with `catch (OperationCanceledException) when (cts.IsCancellationRequested)`). A failure in a later 100-item batch discards earlier batches' results (groups under 100 items are unaffected). The world-list fetch tries once per session; its Reload button retries. Missing/odd JSON in a listing fails the whole refresh with a technical message.

## 8. Status

*Update this as you test.*

- **Built and in daily use:** hub and module toggles, groups, search/add, prices and outlier filter, settings, scope dropdowns, sorting, icons and tooltips, detail view, recent sales.
- **Built, not yet tested in game (as of this brief):** buyer-fee toggle, orange NPC-price highlight, hover lookup hotkey, hotkey rebinding, quick-look + "Add to group", click-to-copy with chat echo, `/smotmb listen`, export/import and `create ... "items"` commands.

**Written from memory of the APIs and never compiled by the author of this code (the likeliest places for build or runtime problems):** Lumina item fields (`Icon, Rarity, LevelEquip, ClassJobCategory, StackSize, PriceLow, PriceMid, IsUnique`) and the `GilShopItem` subrow sheet scan (if it fails, orange highlighting silently turns off and a warning is logged); `SeStringBuilder.AddItemLink`; `ImGui.GetClipboardText()` (might be `GetClipboardTextS()`); `ImGuiMouseButton.Right`, `ImGuiHoveredFlags.AllowWhenDisabled`; `VirtualKey` names (`CONTROL, MENU, LSHIFT, ...`); `wrap.Handle` (older: `ImGuiHandle`); Universalis field names (`recentHistory, regularSaleVelocity, tax, listings`); whether `GameGui.HoveredItem` fires for chat links and every window.

## 9. Ideas queue (not built)

- A Dalamud toast notification on refresh failure, with a settings checkbox to turn toasts off (the friendly error wording already exists in `FriendlyError.cs`).
- "Take-home if I list at this price" line using the seller tax (Universalis has a per-world tax-rates endpoint; needs a home-world setting).
- Listen mode filtered to a channel/sender (e.g. only one person in Free Company chat); would need to be explicit-name-only for safety.
- Optional: side-by-side edit lists, ImGui's built-in table sorting for column headers, toast instead of chat echo for "copied".
- Dalamud has a market board service (`IMarketBoard`) that may allow reading prices from boards opened in game; not investigated.
- Possible future modules (none chosen yet).

## 10. Working style with the owner

Owner assumes basic coding knowledge but is learning; likes to understand the gist of why something works, and welcomes notes on what is cheap vs expensive to change later. They test in game and paste build errors back. Changes are best delivered as whole files (or clearly marked patches with where they go), in batches; bugs one at a time. Usage on the AI side is limited, so keep chats short and ask for only the files needed.
