// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.Toolbar.cs  -  TOP BAR: GROUP PICKER, REFRESH, SETTINGS, STATUS LINE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Part of the MarketBoardWindow class (see MarketBoardWindow.cs).
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead

namespace SmotPlugins.Modules.MarketBoard;

internal sealed partial class MarketBoardWindow
{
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
        var refreshIds = RefreshTargets(group);
        ImGui.BeginDisabled(loading || refreshIds.Count == 0);
        if (ImGui.Button("Refresh")) Refresh(refreshIds, scope);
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
}
