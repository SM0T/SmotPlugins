// =====================================================================================
// Modules/MarketBoard/MarketBoardWindow.cs  -  THE UI
// Top half: the toolbar, then ONE of two screens:
//   1) SUMMARY: one row per item in the selected group (average, lowest trusted, confidence)
//   2) DETAIL:  click a row -> every listing for that item, outliers flagged, "< Back" button
// Bottom half: the edit area (always visible): create/rename groups, share codes, search items,
// search and add items. (Items are removed with the X in the list above.)
// Which top screen shows is decided by ONE nullable field (selectedItem). null = summary.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.MarketBoard;

// Results are cached PER ITEM and tagged with the SCOPE they came from.
// IDEA: CACHE KEY DESIGN. Ask "what would make this stored answer wrong?" Here: a different
// item or a different scope. Anything else (switching groups, adding an item) can't make it
// wrong, so it must NOT throw the data away.
internal sealed record ItemData(MarketSnapshot Snapshot, PriceSummary Summary, DateTimeOffset FetchedAt);
internal sealed record MarketCache(string Scope, IReadOnlyDictionary<uint, ItemData> Items);

internal enum SortColumn { None, Item, Average, Lowest, Confidence }

internal sealed class MarketBoardWindow : Window, IDisposable
{
    // Summaries include a freshness score that decays with time, so recompute them now and
    // then (cheap: no network, just math on data we already hold).
    private const double RecomputeEverySeconds = 60;

    // IDEA: NEVER SIZE AN AUTO-SIZING CONTAINER FROM ITS OWN AVAILABLE SPACE. The old group
    // dropdown made each row "popup width minus the button", but the popup sizes itself to fit
    // its rows. Every frame the rows got a hair wider, so the popup grew a hair wider, forever,
    // until it hit the screen edge. A FIXED number breaks the feedback loop.
    private const float GroupComboWidth = 220f;

    private static readonly Vector4 Red = new(1f, 0.4f, 0.4f, 1f);
    private static readonly Vector4 Gold = new(1f, 0.84f, 0.2f, 1f);   // priced below the vendor's buy-back

    private readonly Configuration config;
    private readonly UniversalisClient client;
    private readonly ItemCatalog catalog;
    private readonly GroupManager groups;
    private readonly ChatItemListener listener;
    private readonly Action openSettings;
    private readonly CancellationTokenSource cts = new();

    private MarketBoardSettings Settings => config.MarketBoard;

    // ---- State shared between the network thread and the UI thread ----------------------
    // IDEA: ATOMIC REFERENCE SWAP. The background task builds a COMPLETE new cache, then
    // assigns it in one step. The UI thread sees either the whole old cache or the whole new one.
    private volatile MarketCache? cache;
    private volatile bool loading;
    private volatile string? error;
    private DateTimeOffset lastRecompute = DateTimeOffset.UtcNow;

    // ---- UI-only state (touched only by the UI thread) ----------------------------------
    private uint? selectedItem;
    private string newGroupName = "";
    private string statusMessage = "";
    private int pendingDelete = -1;     // index of the group whose delete button is "armed"

    // How the item list is ordered. None = the order items were added (the "original" order).
    // This is only a VIEW: the saved group order is never changed.
    private SortColumn sortColumn = SortColumn.None;
    private bool sortAscending = true;


    private string searchText = "";
    private string lastSearch = "\0";   // impossible value so the first frame always runs a search
    private int lastSearchMax = -1;
    private List<(uint Id, string Name)> searchResults = new();
    private string searchHint = "";

    // ---- Window sizing: grow/shrink when layout settings change --------------------------
    private Vector2 lastWindowSize;
    private float rowHeight = 20f;
    private int lastLayoutRows;
    private float pendingHeightDelta;
    private bool forcingSize;
    private float editAreaHeight;     // measured: how tall the edit area is, so the history can match it

    public MarketBoardWindow(Configuration config, UniversalisClient client, ItemCatalog catalog,
        GroupManager groups, ChatItemListener listener, Action openSettings)
        : base("Smot's Market Board###SmotMarketBoard")
    {
        this.config = config;
        this.client = client;
        this.catalog = catalog;
        this.groups = groups;
        this.listener = listener;
        this.openSettings = openSettings;

        Size = new Vector2(620, 700);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 300),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    // PreDraw runs just before the window is drawn. IDEA: ONE-SHOT OVERRIDE. Normally we only
    // suggest a size on first use so the player can resize freely. When a layout setting changes
    // we FORCE a new size for exactly one frame, then go back to hands-off.
    public override void PreDraw()
    {
        if (pendingHeightDelta != 0 && lastWindowSize.Y > 0)
        {
            Size = new Vector2(lastWindowSize.X, Math.Max(300f, lastWindowSize.Y + pendingHeightDelta));
            SizeCondition = ImGuiCond.Always;
            pendingHeightDelta = 0;
            forcingSize = true;
        }
        else if (forcingSize)
        {
            SizeCondition = ImGuiCond.FirstUseEver;
            forcingSize = false;
        }
    }

    // ---- Layout math (one place, so the table and the window-resize can't disagree) --------
    // IDEA: A LAYOUT THAT NEVER JUMPS HAS NO "AUTO" PARTS. The item list is always exactly
    // ListRows tall: fewer items leave blank space, more items scroll inside it. So the height of
    // everything is a pure function of the settings, never of how many items you happen to have.
    // (Two settings, "min" and "max" rows, can't do this: between min and max the list GROWS as
    // you add items, and everything below it moves.)
    //
    // What the WINDOW is sized for: the list area plus the search-results list.
    private int LayoutRows() => Settings.ListRows + Settings.EditRows;

    // Called by the settings window after a layout slider moves. We compare the layout height
    // before and after, and ask for one forced resize by the difference.
    public void OnLayoutChanged()
    {
        var now = LayoutRows();
        pendingHeightDelta += (now - lastLayoutRows) * rowHeight;
        lastLayoutRows = now;
    }

    // Fill whatever is left of a fixed-height area with empty space.
    private void PadTo(float areaTop, float areaHeight)
    {
        var remaining = areaHeight - (ImGui.GetCursorPosY() - areaTop);
        if (remaining > 0) ImGui.Dummy(new Vector2(0, remaining));
    }

    // Called by the settings window when the outlier range changes, and once a minute by Draw.
    public void RecomputeSummaries()
    {
        lastRecompute = DateTimeOffset.UtcNow;
        var c = cache;
        if (c == null) return;

        var now = DateTimeOffset.UtcNow;
        var range = Settings.OutlierRange;
        var items = c.Items.ToDictionary(
            kv => kv.Key,
            kv => kv.Value with { Summary = MarketStats.Summarize(kv.Value.Snapshot, now, range) });
        cache = c with { Items = items };
    }

    // =================================================================================
    // DRAW  (runs every frame, so: no waiting, no heavy work)
    // =================================================================================
    public override void Draw()
    {
        lastWindowSize = ImGui.GetWindowSize();
        rowHeight = ImGui.GetTextLineHeightWithSpacing();
        lastLayoutRows = LayoutRows();

        if ((DateTimeOffset.UtcNow - lastRecompute).TotalSeconds > RecomputeEverySeconds)
            RecomputeSummaries();

        // Grab the cache ONCE per frame and use it for every row below, so a refresh finishing
        // mid-frame can't show half old, half new data. Only use it if it's for the CURRENT scope.
        var scope = Settings.ResolveScope();
        var c = cache;
        var items = c != null && c.Scope == scope ? c.Items : null;

        DrawToolbar(scope, items);
        ImGui.Separator();

        // If the selected item vanished (group deleted via chat command, item removed), fall back.
        uint? detailId = selectedItem is { } sid && CurrentGroup?.ItemIds.Contains(sid) == true ? sid : null;
        if (detailId is { } id) DrawDetail(id, items);
        else { selectedItem = null; DrawSummary(items); }

        ImGui.Spacing();
        ImGui.Separator();

        // The bottom slot is shared. Normally it's the edit area. While an item's details are
        // open it becomes that item's sales history, drawn at EXACTLY the edit area's measured
        // height, so switching between the two never moves anything.
        // IDEA: MEASURE INSTEAD OF CALCULATE. Adding up every row, padding and spacing by hand
        // would break the moment one of them changed. Drawing it and asking "how tall was that?"
        // can't drift.
        var bottomTop = ImGui.GetCursorPosY();
        if (detailId is { } hid)
        {
            var height = editAreaHeight > 80f ? editAreaHeight : TableHeight(Settings.EditRows) + 6 * rowHeight;
            DrawHistory(hid, items, bottomTop, height);
        }
        else
        {
            DrawEditArea();
            editAreaHeight = ImGui.GetCursorPosY() - bottomTop;
        }
    }

    private ItemGroup? CurrentGroup =>
        Settings.Groups.Count == 0 ? null
            : Settings.Groups[Math.Clamp(Settings.SelectedGroup, 0, Settings.Groups.Count - 1)];

    // Pixel height of a table showing `rows` rows plus a header row.
    private float TableHeight(int rows) => (rows + 1) * rowHeight + 6f;

    // ---- Top bar: group picker (with delete), refresh, settings -------------------------
    private void DrawToolbar(string scope, IReadOnlyDictionary<uint, ItemData>? items)
    {
        var group = CurrentGroup;

        ImGui.SetNextItemWidth(GroupComboWidth);
        if (ImGui.BeginCombo("##group", group?.Name ?? "(no groups yet)"))
        {
            int? deleteIndex = null;
            for (var i = 0; i < Settings.Groups.Count; i++)
            {
                // Fixed width (see GroupComboWidth): the name gets most of the row, the delete
                // button gets the rest. Long names are clipped by the Selectable.
                if (ImGui.Selectable($"{Settings.Groups[i].Name}##g{i}", i == Settings.SelectedGroup,
                        ImGuiSelectableFlags.None, new Vector2(GroupComboWidth - 80f, 0)))
                {
                    Settings.SelectedGroup = i;
                    selectedItem = null;
                    config.Save();
                }

                // IDEA: TWO-CLICK CONFIRM, with no popup needed. First click "arms" the button
                // (it turns red and says Delete?); a second click on the SAME row really deletes.
                // The arm resets when the dropdown closes. Immediate-mode UIs make this trivial:
                // it's one int of state.
                ImGui.SameLine();
                var armed = pendingDelete == i;
                if (armed) ImGui.PushStyleColor(ImGuiCol.Button, Red);
                if (ImGui.SmallButton(armed ? $"Delete?##d{i}" : $"x##d{i}"))
                {
                    if (armed) deleteIndex = i;
                    else pendingDelete = i;
                }
                if (armed) ImGui.PopStyleColor();
            }
            ImGui.EndCombo();

            // Delete AFTER the loop (never change a list while looping over it).
            if (deleteIndex is { } di)
            {
                statusMessage = $"Deleted group \"{groups.DeleteAt(di)}\".";
                pendingDelete = -1;
                selectedItem = null;
            }
        }
        else
        {
            pendingDelete = -1;     // dropdown closed: disarm
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(loading || group is null || group.ItemIds.Count == 0);
        if (ImGui.Button("Refresh")) Refresh(group!, scope);
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("Settings")) openSettings();

        ImGui.SameLine();
        ImGui.BeginDisabled(sortColumn == SortColumn.None);
        if (ImGui.Button("Reset sort")) sortColumn = SortColumn.None;
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Back to the order items were added. Click a column title to sort.");

        // Status line: which scope the numbers use, and how old the oldest one is.
        if (loading) { ImGui.SameLine(); ImGui.TextDisabled("loading..."); }
        else
        {
            DateTimeOffset? oldest = null;
            if (group != null && items != null)
                foreach (var id in group.ItemIds)
                    if (items.TryGetValue(id, out var d) && (oldest == null || d.FetchedAt < oldest))
                        oldest = d.FetchedAt;

            ImGui.SameLine();
            ImGui.TextDisabled(oldest is { } t ? $"{scope} | oldest data {t.LocalDateTime:t}" : scope);
        }

        // EXACTLY ONE line is always drawn here (a space when there's nothing to say), so a message
        // appearing or disappearing never pushes the rest of the window up or down.
        if (error is { } err) ImGui.TextColored(Red, $"Error: {err}");
        else if (listener.IsListening)
        {
            ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f),
                $"Listening (Echo chat): linked items go into \"{listener.TargetName}\"");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop##listen")) listener.Stop();
        }
        else ImGui.TextDisabled(statusMessage.Length > 0 ? statusMessage : " ");
    }

    // ---- Screen 1: summary rows ---------------------------------------------------------
    private void DrawSummary(IReadOnlyDictionary<uint, ItemData>? items)
    {
        var group = CurrentGroup;
        if (group is null)
        {
            ImGui.TextDisabled("Create a group below to get started.");
            ImGui.Dummy(new Vector2(0, TableHeight(Settings.ListRows) - rowHeight));
            return;
        }

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchProp
                    | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("summary", 5, flags, new Vector2(0, TableHeight(Settings.ListRows))))
            return;   // BeginTable returns false if hidden/clipped; only call EndTable when true

        ImGui.TableSetupScrollFreeze(0, 1);   // keep the header visible while scrolling
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("Average", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Lowest trusted", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Confidence", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("##remove", ImGuiTableColumnFlags.WidthFixed, 30f);   // the X buttons

        // CHANGED: our own header row (instead of TableHeadersRow) so the titles can be clicked to
        // sort. It is the first row submitted, so ScrollFreeze above still keeps it pinned.
        ImGui.TableNextRow();
        ImGui.TableNextColumn(); HeaderCell(SortColumn.Item, "Item");
        ImGui.TableNextColumn(); HeaderCell(SortColumn.Average, "Average");
        ImGui.TableNextColumn(); HeaderCell(SortColumn.Lowest, "Lowest trusted");
        ImGui.TableNextColumn(); HeaderCell(SortColumn.Confidence, "Confidence");
        ImGui.TableNextColumn();   // the X column has no title

        // Remove AFTER the loop, never during it (the classic "collection was modified" crash).
        uint? toRemove = null;

        foreach (var id in SortedIds(group, items))
        {
            ImGui.TableNextRow();

            // The name is the clickable part (opens the detail view). It does NOT span the whole
            // row any more, so the X button at the right end can't fight it for clicks.
            ImGui.TableNextColumn();
            DrawIcon(id, ImGui.GetTextLineHeight());     // same height as a text line, so rows don't grow
            if (ImGui.IsItemClicked()) CopyItem(id);                   // click the icon: copy the name
            ItemTooltip(id);
            ImGui.SameLine();
            if (ImGui.Selectable($"{catalog.NameOf(id)}##row{id}"))
                selectedItem = id;                                     // click the name: open the details
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) CopyItem(id);   // right-click the name: copy it
            ItemTooltip(id);

            var d = items != null && items.TryGetValue(id, out var found) ? found : null;
            if (d != null && d.Summary.TrustedListings > 0)
            {
                var s = d.Summary;
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{s.Average:N0}");
                // Gold = cheaper than a vendor pays for it: buy it here, sell it to an NPC, profit.
                var lowest = s.LowestTrusted!.PricePerUnit;
                var vendor = catalog.GetInfo(id).VendorSell;
                ImGui.TableNextColumn();
                if (vendor > 0 && lowest < vendor) ImGui.TextColored(Gold, $"{lowest:N0}");
                else ImGui.TextUnformatted($"{lowest:N0}");
                ImGui.TableNextColumn(); ImGui.TextColored(ConfidenceColor(s.ConfidencePct), $"{s.ConfidenceLabel} ({s.ConfidencePct}%)");
            }
            else
            {
                // "-" = not fetched yet for this scope. "no listings" = fetched, nothing for sale.
                var text = d == null ? "-" : "no listings";
                ImGui.TableNextColumn(); ImGui.TextDisabled(text);
                ImGui.TableNextColumn(); ImGui.TextDisabled(text);
                ImGui.TableNextColumn(); ImGui.TextDisabled(text);
            }

            // Remove-from-group button, last column, on every row.
            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"X##rm{id}")) toRemove = id;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove from this group");
        }
        ImGui.EndTable();

        if (toRemove is { } rid)
        {
            group.ItemIds.Remove(rid);
            config.Save();       // the price cache is untouched, so re-adding it later shows data instantly
        }
    }

    // ---- Icons, hover info, sorting helpers ----------------------------------------------
    // Draws the item's picture. The texture service loads it in the background, and
    // GetWrapOrEmpty gives a blank placeholder until it's ready, so this never blocks a frame.
    private void DrawIcon(uint itemId, float size)
    {
        var iconId = catalog.IconOf(itemId);
        if (iconId == 0) { ImGui.Dummy(new Vector2(size, size)); return; }   // keep the alignment

        var wrap = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId)).GetWrapOrEmpty();
        ImGui.Image(wrap.Handle, new Vector2(size, size));    // NOTE: older versions: wrap.ImGuiHandle
    }

    // Call right after drawing something: if the mouse is over it, show the item's details,
    // laid out like the in-game tooltip.
    private void ItemTooltip(uint id)
    {
        if (!ImGui.IsItemHovered()) return;

        var info = catalog.GetInfo(id);
        ImGui.BeginTooltip();
        ImGui.TextColored(RarityColor(info.Rarity), catalog.NameOf(id));

        var meta = new List<string>();
        if (info.Category.Length > 0) meta.Add(info.Category);
        if (info.ItemLevel > 0) meta.Add($"Item level {info.ItemLevel}");
        if (info.RequiredLevel > 0) meta.Add($"Requires level {info.RequiredLevel}");
        if (meta.Count > 0) ImGui.TextDisabled(string.Join("  |  ", meta));
        if (info.Jobs.Length > 0) ImGui.TextDisabled(info.Jobs);

        if (info.Description.Length > 0)
        {
            ImGui.Separator();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);     // wrap long descriptions
            ImGui.TextUnformatted(info.Description);
            ImGui.PopTextWrapPos();
        }

        ImGui.Separator();
        var facts = new List<string>();
        if (info.StackSize > 1) facts.Add($"Stack of {info.StackSize}");
        if (info.IsUnique) facts.Add("Unique");
        facts.Add($"ID {id}");
        ImGui.TextDisabled(string.Join("  |  ", facts));

        if (info.VendorSell > 0)
        {
            ImGui.TextColored(Gold, $"Sells to vendors for {info.VendorSell:N0} gil");
            ImGui.TextDisabled("Market prices below this show in gold.");
        }

        ImGui.TextDisabled("Click the icon (or right-click the name) to copy the name.");
        ImGui.EndTooltip();
    }

    // Item name colors, roughly matching the game (white / green / blue / purple / pink).
    private static Vector4 RarityColor(byte rarity) => rarity switch
    {
        2 => new Vector4(0.45f, 0.9f, 0.45f, 1f),
        3 => new Vector4(0.45f, 0.65f, 1f, 1f),
        4 => new Vector4(0.75f, 0.5f, 1f, 1f),
        7 => new Vector4(1f, 0.55f, 0.8f, 1f),
        _ => new Vector4(1f, 1f, 1f, 1f),
    };

    // Copies the item's name to the clipboard and echoes a chat line with a REAL item link, which
    // you can hover in the chat log to see the game's own tooltip. A plugin can't put a game link
    // on the clipboard (the clipboard only holds plain text), so the echo is how you get a link.
    private void CopyItem(uint id)
    {
        ImGui.SetClipboardText(catalog.NameOf(id));

        var message = new SeStringBuilder()
            .AddText($"{ChatItemListener.OwnPrefix} Copied ")
            .AddItemLink(id, false)
            .AddText(" to your clipboard.")
            .Build();
        Plugin.ChatGui.Print(message);
    }

    // A clickable column title. Click cycles: ascending, then descending, then back to the
    // original order. The active column shows ^ (ascending) or v (descending).
    private void HeaderCell(SortColumn column, string title)
    {
        var active = sortColumn == column;
        var arrow = !active ? "" : sortAscending ? " ^" : " v";
        if (!ImGui.Selectable($"{title}{arrow}##hdr{column}")) return;

        if (!active) { sortColumn = column; sortAscending = true; }
        else if (sortAscending) sortAscending = false;
        else sortColumn = SortColumn.None;
    }

    // The group's items in display order. With no sort active it's the saved list itself.
    // Items that have no price data yet always sink to the bottom, whichever direction you sort,
    // so "lowest first" never starts with a pile of blanks.
    private List<uint> SortedIds(ItemGroup group, IReadOnlyDictionary<uint, ItemData>? items)
    {
        if (sortColumn == SortColumn.None) return group.ItemIds;

        if (sortColumn == SortColumn.Item)
        {
            var byName = StringComparer.OrdinalIgnoreCase;
            return (sortAscending
                ? group.ItemIds.OrderBy(id => catalog.NameOf(id), byName)
                : group.ItemIds.OrderByDescending(id => catalog.NameOf(id), byName)).ToList();
        }

        double? ValueOf(uint id)
        {
            if (items == null || !items.TryGetValue(id, out var d) || d.Summary.TrustedListings == 0) return null;
            return sortColumn switch
            {
                SortColumn.Average => d.Summary.Average,
                SortColumn.Lowest => (double)d.Summary.LowestTrusted!.PricePerUnit,
                SortColumn.Confidence => (double)d.Summary.ConfidencePct,
                _ => null,
            };
        }

        var withData = group.ItemIds.Where(id => ValueOf(id).HasValue).ToList();
        var without = group.ItemIds.Where(id => !ValueOf(id).HasValue);
        var sorted = sortAscending
            ? withData.OrderBy(id => ValueOf(id)!.Value)
            : withData.OrderByDescending(id => ValueOf(id)!.Value);
        return sorted.Concat(without).ToList();
    }

    // ---- Screen 2: one item, TOP half: its current listings --------------------------------
    // (The sales history for the same item fills the bottom half: see DrawHistory.)
    private void DrawDetail(uint id, IReadOnlyDictionary<uint, ItemData>? items)
    {
        // The detail screen fills the SAME height as the summary area, so clicking a row and
        // pressing Back never moves anything below.
        var areaTop = ImGui.GetCursorPosY();
        var areaHeight = TableHeight(Settings.ListRows);

        if (ImGui.Button("< Back")) { selectedItem = null; return; }
        ImGui.SameLine();
        DrawIcon(id, 32f);
        if (ImGui.IsItemClicked()) CopyItem(id);
        ItemTooltip(id);
        ImGui.SameLine();
        ImGui.TextUnformatted(catalog.NameOf(id));
        if (ImGui.IsItemClicked()) CopyItem(id);
        ItemTooltip(id);

        var d = items != null && items.TryGetValue(id, out var found) ? found : null;
        if (d == null)
        {
            ImGui.TextDisabled("No data. Press Refresh.");
            PadTo(areaTop, areaHeight);
            return;
        }

        var s = d.Summary;
        if (s.TotalListings > 0)
        {
            ImGui.TextUnformatted($"Average (trusted): {s.Average:N0} gil");
            ImGui.TextUnformatted($"Lowest trusted: {s.LowestTrusted!.PricePerUnit:N0} gil on {s.LowestTrusted.World}");
            ImGui.TextUnformatted($"Nearest to average: {s.Nearest!.PricePerUnit:N0} gil on {s.Nearest.World}");
            ImGui.TextUnformatted($"Used {s.TrustedListings} of {s.TotalListings} listings ({s.Outliers.Count} ignored as outliers)");

            ImGui.TextColored(ConfidenceColor(s.ConfidencePct), $"Confidence: {s.ConfidenceLabel} ({s.ConfidencePct}%)");
            ImGui.TextDisabled($"sample {s.SizeScore:P0}   freshness {s.FreshScore:P0}   consistency {s.SpreadScore:P0}   price floor {s.FloorScore:P0}   clean {s.CleanScore:P0}");
        }
        else ImGui.TextDisabled("No current listings.");

        var vendor = catalog.GetInfo(id).VendorSell;
        if (vendor > 0) ImGui.TextDisabled($"Vendor sell price {vendor:N0} gil. Prices below it are shown in gold.");

        // The listing table takes whatever is left of the area (but never less than 3 rows).
        var used = ImGui.GetCursorPosY() - areaTop;
        var tableHeight = Math.Max(TableHeight(3), areaHeight - used);
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("detail", 5, flags, new Vector2(0, tableHeight))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Price / unit");
        ImGui.TableSetupColumn("Qty");
        ImGui.TableSetupColumn("HQ");
        ImGui.TableSetupColumn("World");
        ImGui.TableSetupColumn("Status");
        ImGui.TableHeadersRow();

        foreach (var l in d.Snapshot.Listings.OrderBy(l => l.PricePerUnit))
        {
            var ignored = s.Outliers.Contains(l);
            // Gold wins over red: a listing below the vendor price is a real, buyable flip even
            // if the filter doesn't trust it for the average (the Status column still says so).
            var color = vendor > 0 && l.PricePerUnit < vendor ? Gold
                : ignored ? Red
                : new Vector4(1f, 1f, 1f, 1f);
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextColored(color, $"{l.PricePerUnit:N0}");
            ImGui.TableNextColumn(); ImGui.TextColored(color, l.Quantity.ToString());
            ImGui.TableNextColumn(); ImGui.TextColored(color, l.IsHq ? "HQ" : "");
            ImGui.TableNextColumn(); ImGui.TextColored(color, l.World);
            ImGui.TableNextColumn(); ImGui.TextColored(color, ignored ? "outlier" : "ok");
        }
        ImGui.EndTable();
    }

    // ---- Screen 2: one item, BOTTOM half: its recent sales ----------------------------------
    // Takes the place of the edit area while an item is open. `areaHeight` is the edit area's
    // measured height, so the window layout is identical in both modes.
    private void DrawHistory(uint id, IReadOnlyDictionary<uint, ItemData>? items, float areaTop, float areaHeight)
    {
        ImGui.TextUnformatted("Recent sales");

        var d = items != null && items.TryGetValue(id, out var found) ? found : null;
        if (d == null)
        {
            ImGui.TextDisabled("No data. Press Refresh.");
            PadTo(areaTop, areaHeight);
            return;
        }

        var sales = d.Snapshot.Sales ?? Array.Empty<Sale>();
        if (sales.Count == 0)
        {
            ImGui.TextDisabled("No recent sales on record.");
            PadTo(areaTop, areaHeight);
            return;
        }

        // Listings are what sellers HOPE to get; sales are what they actually got.
        var typical = MarketStats.MedianSalePrice(sales) ?? 0;
        var velocity = d.Snapshot.SalesPerDay > 0 ? $", about {d.Snapshot.SalesPerDay:0.#} sold per day" : "";
        ImGui.TextDisabled($"Typical sale {typical:N0} gil{velocity}");

        var vendor = catalog.GetInfo(id).VendorSell;
        var used = ImGui.GetCursorPosY() - areaTop;
        var tableHeight = Math.Max(TableHeight(2), areaHeight - used);
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("sales", 5, flags, new Vector2(0, tableHeight))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Price / unit");
        ImGui.TableSetupColumn("Qty");
        ImGui.TableSetupColumn("HQ");
        ImGui.TableSetupColumn("World");
        ImGui.TableSetupColumn("When");
        ImGui.TableHeadersRow();

        foreach (var sale in sales.OrderByDescending(x => x.Time))      // newest first
        {
            var color = vendor > 0 && sale.PricePerUnit < vendor ? Gold : new Vector4(1f, 1f, 1f, 1f);
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextColored(color, $"{sale.PricePerUnit:N0}");
            ImGui.TableNextColumn(); ImGui.TextColored(color, sale.Quantity.ToString());
            ImGui.TableNextColumn(); ImGui.TextColored(color, sale.IsHq ? "HQ" : "");
            ImGui.TableNextColumn(); ImGui.TextColored(color, sale.World);
            ImGui.TableNextColumn(); ImGui.TextColored(color, Ago(sale.Time));
        }
        ImGui.EndTable();
    }

    // "5m ago", "3h ago", "2d ago": easier to read at a glance than a clock time.
    private static string Ago(DateTimeOffset time)
    {
        var span = DateTimeOffset.UtcNow - time;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}m ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}h ago";
        return $"{(int)span.TotalDays}d ago";
    }

    // =================================================================================
    // EDIT AREA  (always visible). Every region has a FIXED height, so nothing below or above
    // it moves when the number of results or members changes. IDEA: STABLE LAYOUT. Reserve
    // space for the maximum and scroll inside it, instead of letting content push things around.
    // =================================================================================
    private void DrawEditArea()
    {
        // ---- Create / rename a group ----
        ImGui.SetNextItemWidth(180);
        ImGui.InputTextWithHint("##newgroup", "Group name", ref newGroupName, 64);
        ImGui.SameLine();
        if (ImGui.Button("Create"))
        {
            var (ok, message) = groups.Create(newGroupName);
            statusMessage = message;
            if (ok) { newGroupName = ""; selectedItem = null; }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Make a new group with the name in the box.");

        ImGui.SameLine();
        ImGui.BeginDisabled(CurrentGroup is null);
        if (ImGui.Button("Rename selected"))
        {
            var (ok, message) = groups.Rename(groups.IndexOf(CurrentGroup!), newGroupName);
            statusMessage = message;
            if (ok) newGroupName = "";
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Give the selected group the name in the box.");

        // ---- Share codes ----
        // Export puts a one-line code on your clipboard; paste it to a friend. Import reads a
        // code from your clipboard and makes a NEW group (it never overwrites one of yours).
        ImGui.BeginDisabled(CurrentGroup is null);
        if (ImGui.Button("Export group"))
        {
            ImGui.SetClipboardText(GroupShare.Export(CurrentGroup!));
            statusMessage = "Share code copied to your clipboard.";
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("Import from clipboard"))
        {
            var (ok, message) = groups.Import(ImGui.GetClipboardText());
            statusMessage = message;
            if (ok) selectedItem = null;
        }

        var group = CurrentGroup;
        if (group is null) return;

        // ---- Search ----
        ImGui.Spacing();
        ImGui.TextUnformatted($"Add items to \"{group.Name}\"");

        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("##search", "Search item name...", ref searchText, 64);
        if (searchText.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("X##clearsearch")) searchText = "";
        }
        UpdateSearch();

        // One line is ALWAYS reserved for the hint (a space when empty) so the list doesn't shift.
        ImGui.TextDisabled(searchHint.Length > 0 ? searchHint : " ");
        DrawSearchResults(group);
    }

    // IDEA: only re-run the search when its INPUTS changed (the text or the result cap), not
    // every frame. Scanning ~40k names 60 times a second for an unchanged query is waste.
    private void UpdateSearch()
    {
        var q = searchText.Trim();
        if (q == lastSearch && Settings.MaxSearchResults == lastSearchMax) return;
        lastSearch = q;
        lastSearchMax = Settings.MaxSearchResults;

        // Searching one letter would match thousands of items and mean nothing; require two.
        if (q.Length < 2)
        {
            searchResults = new();
            searchHint = q.Length == 0 ? "" : "Type at least 2 letters.";
            return;
        }

        searchResults = catalog.Search(q, Settings.MaxSearchResults, out var total);
        searchHint = total == 0 ? "No matches."
            : total > searchResults.Count ? $"Showing {searchResults.Count} of {total} matches. Type more to narrow."
            : total == 1 ? "1 match." : $"{total} matches.";
    }

    private void DrawSearchResults(ItemGroup group)
    {
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("results", 2, flags, new Vector2(0, Settings.EditRows * rowHeight + 6f))) return;

        ImGui.TableSetupColumn("add", ImGuiTableColumnFlags.WidthFixed, 44f);
        ImGui.TableSetupColumn("name", ImGuiTableColumnFlags.WidthStretch);

        foreach (var (id, name) in searchResults)
        {
            if (group.ItemIds.Contains(id)) continue;     // already in the group
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"Add##add{id}"))
            {
                group.ItemIds.Add(id);     // cache untouched: existing prices stay visible
                config.Save();
            }
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
        }
        ImGui.EndTable();
    }

    // =================================================================================
    // REFRESH  (kicks off background work; never blocks the UI)
    // =================================================================================
    private void Refresh(ItemGroup group, string scope)
    {
        var now = DateTimeOffset.UtcNow;
        var baseCache = cache is { } c && c.Scope == scope ? c : null;
        var cooldown = Settings.RefreshCooldownSeconds;     // now a setting

        // Only ask Universalis about items we have no data for, or whose data is older than the
        // cooldown. IDEA: DON'T REFETCH WHAT YOU ALREADY HAVE.
        var toFetch = group.ItemIds.Distinct().Where(id =>
            baseCache == null
            || !baseCache.Items.TryGetValue(id, out var d)
            || (now - d.FetchedAt).TotalSeconds >= cooldown).ToList();

        if (toFetch.Count == 0)
        {
            statusMessage = $"Already up to date (data is under {cooldown}s old).";
            return;
        }

        statusMessage = "";
        loading = true;
        error = null;
        var range = Settings.OutlierRange;

        _ = Task.Run(async () =>
        {
            try
            {
                var fetched = await client.FetchAsync(scope, toFetch, cts.Token);
                var stamp = DateTimeOffset.UtcNow;

                // MERGE into what we already had instead of replacing it.
                var merged = new Dictionary<uint, ItemData>(
                    baseCache?.Items ?? Enumerable.Empty<KeyValuePair<uint, ItemData>>());

                foreach (var id in toFetch)
                {
                    // Items Universalis returned nothing for still get an entry (zero listings),
                    // so they show "no listings" and aren't re-requested on every click.
                    var snap = fetched.TryGetValue(id, out var s)
                        ? s
                        : new MarketSnapshot(id, Array.Empty<Listing>(), DateTimeOffset.MinValue);
                    merged[id] = new ItemData(snap, MarketStats.Summarize(snap, stamp, range), stamp);
                }

                cache = new MarketCache(scope, merged);    // the atomic swap
            }
            catch (OperationCanceledException) { /* window closed mid-request: fine */ }
            catch (Exception ex)
            {
                error = ex.Message;
                Plugin.Log.Error(ex, "Market refresh failed");
            }
            finally { loading = false; }
        });
    }

    private static Vector4 ConfidenceColor(int pct) =>
        pct >= 75 ? new Vector4(0.4f, 1f, 0.4f, 1f)
        : pct >= 45 ? new Vector4(1f, 0.85f, 0.3f, 1f)
        : Red;

    public void Dispose() => cts.Cancel();
}
