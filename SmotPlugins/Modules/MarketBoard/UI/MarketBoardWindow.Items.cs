// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.Items.cs  -  ITEM HELPERS: ICONS, HOVER TOOLTIP, PRICE COLORS, COPY
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Part of the MarketBoardWindow class (see MarketBoardWindow.cs).
// =====================================================================================
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Textures;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed partial class MarketBoardWindow
{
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

        var npcPrice = catalog.NpcPriceOf(id);
        if (npcPrice > 0) ImGui.TextColored(Orange, $"Sold by NPC shops for {npcPrice:N0} gil");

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

    // ONE rule for price colors, used by every table, in this order:
    //   gold   = below what a vendor pays you (buy here, sell to an NPC, profit)
    //   orange = above what an NPC shop charges (pointless to buy here, buy from the NPC)
    //   red    = an outlier (the filter doesn't trust it)
    //   white  = normal
    // IDEA: a decision made in several places belongs in ONE function, so the tables can't disagree.
    private static Vector4 PriceColor(double price, uint vendorSell, uint npcPrice, bool outlier) =>
        vendorSell > 0 && price < vendorSell ? Gold
        : npcPrice > 0 && price > npcPrice ? Orange
        : outlier ? Red
        : new Vector4(1f, 1f, 1f, 1f);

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

    private static Vector4 ConfidenceColor(int pct) =>
        pct >= 75 ? new Vector4(0.4f, 1f, 0.4f, 1f)
        : pct >= 45 ? new Vector4(1f, 0.85f, 0.3f, 1f)
        : Red;
}
