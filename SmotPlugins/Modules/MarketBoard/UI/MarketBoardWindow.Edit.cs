// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.Edit.cs  -  THE EDIT AREA: GROUPS, SHARE CODES, ITEM SEARCH
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Part of the MarketBoardWindow class (see MarketBoardWindow.cs).
// =====================================================================================
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead

namespace SmotPlugins.Modules.MarketBoard;

internal sealed partial class MarketBoardWindow
{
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
}
