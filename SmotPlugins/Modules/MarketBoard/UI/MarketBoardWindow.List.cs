// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.List.cs  -  THE ITEM LIST (rows, sorting, remove buttons)
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Part of the MarketBoardWindow class (see MarketBoardWindow.cs).
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead

namespace SmotPlugins.Modules.MarketBoard;

internal sealed partial class MarketBoardWindow
{
    // How the list can be ordered. None = the order items were added.
    // (A nested type keeps this enum next to the only code that uses it.)
    internal enum SortColumn { None, Item, Average, Lowest, Confidence }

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

        // Our own header row (instead of TableHeadersRow) so the titles can be clicked to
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
                // This column always shows the LISTED price (no fee), and its color matches that number.
                // Gold: cheaper than a vendor pays. Orange: dearer than an NPC shop sells it for.
                var lowest = s.LowestTrusted!.PricePerUnit;
                var vendor = catalog.GetInfo(id).VendorSell;
                var npc = catalog.NpcPriceOf(id);
                ImGui.TableNextColumn();
                if (vendor > 0 && lowest < vendor) ImGui.TextColored(Gold, $"{lowest:N0}");
                else if (npc > 0 && lowest > npc) ImGui.TextColored(Orange, $"{lowest:N0}");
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
}
