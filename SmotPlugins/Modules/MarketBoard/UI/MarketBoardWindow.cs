// =====================================================================================
// Modules/MarketBoard/MarketBoardWindow.cs  -  THE UI
// Two "screens" inside one window:
//   1) SUMMARY: one row per item in the selected group (average, lowest trusted, confidence)
//   2) DETAIL:  click a row -> every listing for that item, outliers flagged, "< Back" button
// Which screen shows is decided by ONE nullable field (selectedItem). null = summary.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.MarketBoard;

// CHANGED: results are now cached PER ITEM instead of as one blob for the current group.
//   * ItemData keeps the raw snapshot AND its summary, so changing a setting (like the outlier
//     range) can recompute summaries without asking Universalis again.
//   * MarketCache remembers which scope (region/DC/world) the data came from, so switching
//     scope never shows prices from the wrong place.
// IDEA: CACHE KEY DESIGN. Ask "what would make this stored answer wrong?" Here: a different
// item (key 1) or a different scope (key 2). Anything else (switching groups, adding an item)
// can't make it wrong, so it must NOT throw the data away.
internal sealed record ItemData(MarketSnapshot Snapshot, PriceSummary Summary, DateTimeOffset FetchedAt);
internal sealed record MarketCache(string Scope, IReadOnlyDictionary<uint, ItemData> Items);

internal sealed class MarketBoardWindow : Window, IDisposable
{
    // Be kind to Universalis: Refresh skips items fetched less than this long ago. Players'
    // uploads trickle in slowly, so asking more often than this returns the same data.
    private const double MinRefetchSeconds = 120;

    // Summaries include a freshness score that decays with time, so recompute them now and
    // then (cheap: no network, just math on data we already hold).
    private const double RecomputeEverySeconds = 60;

    private static readonly Vector4 Red = new(1f, 0.4f, 0.4f, 1f);

    private readonly Configuration config;
    private readonly UniversalisClient client;
    private readonly ItemCatalog catalog;
    private readonly GroupManager groups;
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
    private string searchText = "";
    private string lastSearch = "";
    private List<(uint Id, string Name)> searchResults = new();
    private string statusMessage = "";
    private int pendingDelete = -1;     // index of the group whose delete button is "armed"

    // ---- Window sizing for the Max Rows setting -----------------------------------------
    private Vector2 lastWindowSize;
    private float rowHeight = 20f;
    private float pendingHeightDelta;
    private bool forcingSize;

    public MarketBoardWindow(Configuration config, UniversalisClient client, ItemCatalog catalog,
        GroupManager groups, Action openSettings)
        : base("Smot's Market Board###SmotMarketBoard")
    {
        this.config = config;
        this.client = client;
        this.catalog = catalog;
        this.groups = groups;
        this.openSettings = openSettings;

        Size = new Vector2(620, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 300),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    // PreDraw runs just before the window is drawn. IDEA: ONE-SHOT OVERRIDE. Normally we only
    // suggest a size on first use so the player can resize freely. When Max Rows changes we need
    // to FORCE a new size for exactly one frame, then go back to hands-off.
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

    // Called by the settings window when the slider moves.
    public void OnMaxRowsChanged(int oldRows, int newRows)
    {
        // Only rows that actually exist change the table's height (a 3-item group never
        // fills 8 rows), so grow/shrink the window by the change in VISIBLE rows.
        var count = CurrentGroup?.ItemIds.Count ?? 0;
        var delta = Math.Min(newRows, count) - Math.Min(oldRows, count);
        pendingHeightDelta += delta * rowHeight;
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
        if (selectedItem is { } id && CurrentGroup?.ItemIds.Contains(id) == true) DrawDetail(id, items);
        else { selectedItem = null; DrawSummary(items); }

        ImGui.Spacing();
        DrawGroupEditor();
    }

    private ItemGroup? CurrentGroup =>
        Settings.Groups.Count == 0 ? null
            : Settings.Groups[Math.Clamp(Settings.SelectedGroup, 0, Settings.Groups.Count - 1)];

    // Table height for N visible rows (+1 for the header). Beyond MaxRows the table scrolls.
    private float TableHeight(int count) =>
        (Math.Min(Settings.MaxRows, Math.Max(1, count)) + 1) * rowHeight + 6f;

    // ---- Top bar: group picker (with delete), refresh, settings -------------------------
    private void DrawToolbar(string scope, IReadOnlyDictionary<uint, ItemData>? items)
    {
        var group = CurrentGroup;

        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("##group", group?.Name ?? "(no groups yet)"))
        {
            int? deleteIndex = null;
            for (var i = 0; i < Settings.Groups.Count; i++)
            {
                // The name takes most of the row; the rest is kept for the delete button.
                var nameWidth = ImGui.GetContentRegionAvail().X - 62;
                if (ImGui.Selectable($"{Settings.Groups[i].Name}##g{i}", i == Settings.SelectedGroup,
                        ImGuiSelectableFlags.None, new Vector2(nameWidth, 0)))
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

        if (error is { } err) ImGui.TextColored(Red, $"Error: {err}");
        else if (statusMessage.Length > 0) ImGui.TextDisabled(statusMessage);
    }

    // ---- Screen 1: summary rows ---------------------------------------------------------
    private void DrawSummary(IReadOnlyDictionary<uint, ItemData>? items)
    {
        var group = CurrentGroup;
        if (group is null) { ImGui.TextDisabled("Create a group below to get started."); return; }
        if (group.ItemIds.Count == 0) { ImGui.TextDisabled("This group is empty. Add items below."); return; }

        // ScrollY + an explicit height = a table that shows MaxRows rows, then scrolls.
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchProp
                    | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("summary", 4, flags, new Vector2(0, TableHeight(group.ItemIds.Count))))
            return;   // BeginTable returns false if hidden/clipped; only call EndTable when true

        ImGui.TableSetupScrollFreeze(0, 1);   // keep the header visible while scrolling
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("Average", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Lowest trusted", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Confidence", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableHeadersRow();

        foreach (var id in group.ItemIds)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (ImGui.Selectable($"{catalog.NameOf(id)}##row{id}", false, ImGuiSelectableFlags.SpanAllColumns))
                selectedItem = id;

            var d = items != null && items.TryGetValue(id, out var found) ? found : null;
            if (d != null && d.Summary.TrustedListings > 0)
            {
                var s = d.Summary;
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{s.Average:N0}");
                // CHANGED: this column was "nearest to average". It now shows the cheapest listing
                // that survived filtering: the price you'd actually have to undercut.
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{s.LowestTrusted!.PricePerUnit:N0}");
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
        }
        ImGui.EndTable();
    }

    // ---- Screen 2: everything about ONE item --------------------------------------------
    private void DrawDetail(uint id, IReadOnlyDictionary<uint, ItemData>? items)
    {
        if (ImGui.Button("< Back")) { selectedItem = null; return; }
        ImGui.SameLine();
        ImGui.TextUnformatted(catalog.NameOf(id));

        var d = items != null && items.TryGetValue(id, out var found) ? found : null;
        if (d == null || d.Summary.TotalListings == 0)
        {
            ImGui.TextDisabled("No data. Press Refresh.");
            return;
        }

        var s = d.Summary;
        ImGui.TextUnformatted($"Average (trusted): {s.Average:N0} gil");
        ImGui.TextUnformatted($"Lowest trusted: {s.LowestTrusted!.PricePerUnit:N0} gil on {s.LowestTrusted.World}");
        ImGui.TextUnformatted($"Nearest to average: {s.Nearest!.PricePerUnit:N0} gil on {s.Nearest.World}");
        ImGui.TextUnformatted($"Used {s.TrustedListings} of {s.TotalListings} listings ({s.Outliers.Count} ignored as outliers)");

        ImGui.TextColored(ConfidenceColor(s.ConfidencePct), $"Confidence: {s.ConfidenceLabel} ({s.ConfidencePct}%)");
        ImGui.TextDisabled($"sample {s.SizeScore:P0}   freshness {s.FreshScore:P0}   consistency {s.SpreadScore:P0}   price floor {s.FloorScore:P0}   clean {s.CleanScore:P0}");

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY;
        if (ImGui.BeginTable("detail", 5, flags, new Vector2(0, TableHeight(d.Snapshot.Listings.Count))))
        {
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
                var color = ignored ? Red : new Vector4(1f, 1f, 1f, 1f);
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextColored(color, $"{l.PricePerUnit:N0}");
                ImGui.TableNextColumn(); ImGui.TextColored(color, l.Quantity.ToString());
                ImGui.TableNextColumn(); ImGui.TextColored(color, l.IsHq ? "HQ" : "");
                ImGui.TableNextColumn(); ImGui.TextColored(color, l.World);
                ImGui.TableNextColumn(); ImGui.TextColored(color, ignored ? "outlier" : "ok");
            }
            ImGui.EndTable();
        }
    }

    // ---- Bottom: create groups, add/remove items ----------------------------------------
    private void DrawGroupEditor()
    {
        if (!ImGui.CollapsingHeader("Edit groups")) return;

        ImGui.SetNextItemWidth(180);
        ImGui.InputTextWithHint("##newgroup", "New group name", ref newGroupName, 64);
        ImGui.SameLine();
        if (ImGui.Button("Create"))
        {
            var (ok, message) = groups.Create(newGroupName);
            statusMessage = message;
            if (ok) { newGroupName = ""; selectedItem = null; }
            // CHANGED: no more `view = null`. Creating a group no longer wipes prices we already have.
        }

        var group = CurrentGroup;
        if (group is null) return;

        // Item search. Only re-run when the text CHANGED (memoization), not every frame.
        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("##search", "Search item name to add...", ref searchText, 64);

        // NEW: clear button, shown only while there's text to clear. Setting the text to ""
        // flows into the change check below, which empties the results.
        if (searchText.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("X##clearsearch")) searchText = "";
        }

        if (searchText != lastSearch)
        {
            lastSearch = searchText;
            searchResults = catalog.Search(searchText, 8);
        }

        foreach (var (id, name) in searchResults)
        {
            if (group.ItemIds.Contains(id)) continue;
            if (ImGui.SmallButton($"Add##add{id}"))
            {
                group.ItemIds.Add(id);     // cache untouched: existing prices stay visible
                config.Save();
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(name);
        }

        // Current members with remove buttons (remove AFTER the loop, never during it).
        ImGui.Separator();
        uint? toRemove = null;
        foreach (var id in group.ItemIds)
        {
            if (ImGui.SmallButton($"X##rm{id}")) toRemove = id;
            ImGui.SameLine();
            ImGui.TextUnformatted(catalog.NameOf(id));
        }
        if (toRemove is { } rid)
        {
            group.ItemIds.Remove(rid);
            config.Save();
        }
    }

    // =================================================================================
    // REFRESH  (kicks off background work; never blocks the UI)
    // =================================================================================
    private void Refresh(ItemGroup group, string scope)
    {
        var now = DateTimeOffset.UtcNow;
        var baseCache = cache is { } c && c.Scope == scope ? c : null;

        // Only ask Universalis about items we have no data for, or whose data is older than the
        // minimum interval. IDEA: DON'T REFETCH WHAT YOU ALREADY HAVE. Fewer requests = faster for
        // you, kinder to the API, and less chance of being rate limited.
        var toFetch = group.ItemIds.Distinct().Where(id =>
            baseCache == null
            || !baseCache.Items.TryGetValue(id, out var d)
            || (now - d.FetchedAt).TotalSeconds >= MinRefetchSeconds).ToList();

        if (toFetch.Count == 0)
        {
            statusMessage = "Already up to date (data is under 2 minutes old).";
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
