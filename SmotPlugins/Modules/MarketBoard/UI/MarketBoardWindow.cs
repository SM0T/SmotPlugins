// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.cs  -  THE MAIN WINDOW (state, layout and the Draw loop)
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// The window is split into several files by topic (all one class, `partial`):
//   MarketBoardWindow.cs          state, constructor, window sizing, layout math, Draw()
//   MarketBoardWindow.Toolbar.cs  group dropdown, Refresh, Settings, status line
//   MarketBoardWindow.List.cs     the item list: rows, sorting, remove buttons
//   MarketBoardWindow.Detail.cs   one item: listings (top) and recent sales (bottom)
//   MarketBoardWindow.Edit.cs     groups, share codes, item search
//   MarketBoardWindow.Items.cs    icons, hover tooltip, price colors, copy-to-clipboard
//   MarketBoardWindow.Refresh.cs  fetching prices in the background
// Which top screen shows (list or detail) is decided by ONE nullable field: selectedItem.
// Null means the list. The bottom slot is the edit area, or an open item's sales history.
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed partial class MarketBoardWindow : Window, IDisposable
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
    private static readonly Vector4 Gold = new(1f, 0.84f, 0.2f, 1f);     // cheaper than a vendor pays you: buy-and-sell profit
    private static readonly Vector4 Orange = new(1f, 0.6f, 0.2f, 1f);    // dearer than an NPC shop sells it: buy it from the NPC

    private readonly Configuration config;
    private readonly UniversalisClient client;
    private readonly ItemCatalog catalog;
    private readonly GroupManager groups;
    private readonly ChatItemListener listener;
    private readonly HotkeyService hotkeys;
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
    private uint? quickLookId;     // an item opened by the hotkey; it may not be in any group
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
        GroupManager groups, ChatItemListener listener, HotkeyService hotkeys, Action openSettings)
        : base("Smot's Market Board###SmotMarketBoard")
    {
        this.config = config;
        this.client = client;
        this.catalog = catalog;
        this.groups = groups;
        this.listener = listener;
        this.hotkeys = hotkeys;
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

    // The hotkey: open one item's details straight away, whether or not it's in a group.
    // IDEA: NO TEMPORARY OBJECTS. The detail view only needs an item id, so a "quick look" is just
    // an id we remember, not a throwaway group that would have to be created, named and cleaned up.
    public void QuickLook(uint id)
    {
        quickLookId = id;
        selectedItem = id;
        IsOpen = true;
        Refresh(new[] { id }, Settings.ResolveScope());    // respects the cooldown: fresh data = no request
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
        uint? detailId = selectedItem is { } sid && (sid == quickLookId || CurrentGroup?.ItemIds.Contains(sid) == true) ? sid : null;
        if (detailId is { } id) DrawDetail(id, items);
        else { selectedItem = null; quickLookId = null; DrawSummary(items); }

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

    public void Dispose() => cts.Cancel();
}
