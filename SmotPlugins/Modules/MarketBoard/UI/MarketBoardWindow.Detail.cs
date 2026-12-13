// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.Detail.cs  -  ONE ITEM: LISTINGS (TOP) AND RECENT SALES (BOTTOM)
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

        // An item opened by the hotkey may not be in this group: offer to keep it.
        if (CurrentGroup is { } target && !target.ItemIds.Contains(id))
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"Add to \"{target.Name}\"##addquick"))
            {
                target.ItemIds.Add(id);
                config.Save();
            }
        }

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
        var npc = catalog.NpcPriceOf(id);
        if (vendor > 0) ImGui.TextDisabled($"Vendor buy-back {vendor:N0} gil (gold = cheaper than this).");
        if (npc > 0) ImGui.TextDisabled($"NPC shops sell it for {npc:N0} gil (orange = dearer than this).");

        // Listed price or what you'd really pay? The radio sets your default; holding the fee key
        // flips it while held (XOR: on + held = off, off + held = on).
        var withFee = Settings.ShowFees != hotkeys.FeeHeld;
        if (ImGui.RadioButton("Listed price", !Settings.ShowFees)) { Settings.ShowFees = false; config.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton("With buyer fee", Settings.ShowFees)) { Settings.ShowFees = true; config.Save(); }
        ImGui.SameLine();
        ImGui.TextDisabled(hotkeys.FeeHeld
            ? $"(flipped: {Settings.FeeKey.Describe()} held)"
            : $"(hold {Settings.FeeKey.Describe()} to flip)");

        // The listing table takes whatever is left of the area (but never less than 3 rows).
        var used = ImGui.GetCursorPosY() - areaTop;
        var tableHeight = Math.Max(TableHeight(3), areaHeight - used);
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("detail", 5, flags, new Vector2(0, tableHeight))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(withFee ? "Cost / unit (with fee)" : "Price / unit");
        ImGui.TableSetupColumn("Qty");
        ImGui.TableSetupColumn("HQ");
        ImGui.TableSetupColumn("World");
        ImGui.TableSetupColumn("Status");
        ImGui.TableHeadersRow();

        foreach (var l in d.Snapshot.Listings.OrderBy(l => l.PricePerUnit))
        {
            var ignored = s.Outliers.Contains(l);

            // The color is decided from the number SHOWN, so with the fee on, a 58 gil listing
            // against a 60 gil vendor price correctly stops being gold (it really costs ~61).
            var cost = withFee ? l.CostPerUnit : l.PricePerUnit;
            var color = PriceColor(cost, vendor, npc, ignored);

            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextColored(color, $"{Math.Round(cost, MidpointRounding.AwayFromZero):N0}");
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
        var npc = catalog.NpcPriceOf(id);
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
            var color = PriceColor(sale.PricePerUnit, vendor, npc, false);     // sales carry no fee data: raw prices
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
}
