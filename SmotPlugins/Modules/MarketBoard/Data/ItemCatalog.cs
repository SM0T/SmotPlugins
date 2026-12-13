// =====================================================================================
// Modules/MarketBoard/Data/ItemCatalog.cs  -  ITEM NAMES FROM THE GAME'S OWN DATA FILES
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// The game ships its data as "Excel sheets" (tables). Dalamud exposes them through
// IDataManager, using a library called Lumina. The Item sheet has one row per item:
// id, name, whether it can be sold, and much more. We read it once and keep a search index.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;   // NOTE: older Dalamud versions used Lumina.Excel.GeneratedSheets

namespace SmotPlugins.Modules.MarketBoard;

// The extra details shown when you hover an item.
internal sealed record ItemInfo(
    string Description, uint ItemLevel, string Category,
    byte Rarity, uint RequiredLevel, string Jobs, uint StackSize,
    uint VendorSell, uint ShopPrice, bool IsUnique)
{
    public static readonly ItemInfo Empty = new("", 0, "", 1, 0, "", 1, 0, 0, false);
}

internal sealed class ItemCatalog
{
    private List<(uint Id, string Name)>? items;
    private Dictionary<uint, string>? names;
    private Dictionary<uint, uint>? icons;     // item id -> icon id (the picture)

    // IDEA: LOAD CHEAP DATA UP FRONT, EXPENSIVE DATA ON DEMAND. Names and icon ids are tiny, so
    // we index all ~40k items once. Descriptions are long text, so we only read one when you
    // actually hover that item, then remember it. (Same trade-off as a database "lazy load".)
    private readonly Dictionary<uint, ItemInfo> infoCache = new();

    // IDEA: LAZY INITIALIZATION. Loading ~40k rows costs a moment, and many sessions never
    // search for items at all. So we build the index the first time someone asks and reuse
    // it after. "Don't pay for it until you use it" shows up in caches, DB connections, DI.
    private void EnsureLoaded()
    {
        if (items != null) return;

        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        items = new List<(uint, string)>();
        names = new Dictionary<uint, string>();
        icons = new Dictionary<uint, uint>();

        foreach (var row in sheet)
        {
            if (row.IsUntradable) continue;                 // can't be on the market board, skip
            var name = row.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) continue;  // lots of placeholder rows have empty names
            items.Add((row.RowId, name));
            names[row.RowId] = name;
            icons[row.RowId] = row.Icon;
        }
    }

    public string NameOf(uint id)
    {
        EnsureLoaded();
        return names!.TryGetValue(id, out var n) ? n : $"Item #{id}";
    }

    // The icon id for an item's picture (0 = none).
    public uint IconOf(uint id)
    {
        EnsureLoaded();
        return icons!.TryGetValue(id, out var icon) ? icon : 0;
    }

    // Hover details: description, item level, category. Read from the game data on first request.
    public ItemInfo GetInfo(uint id)
    {
        if (infoCache.TryGetValue(id, out var cached)) return cached;

        var info = ItemInfo.Empty;
        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        if (sheet.TryGetRow(id, out var row))
        {
            info = new ItemInfo(
                row.Description.ExtractText(),
                row.LevelItem.RowId,
                row.ItemUICategory.ValueNullable?.Name.ExtractText() ?? "",
                row.Rarity,
                row.LevelEquip,
                row.ClassJobCategory.ValueNullable?.Name.ExtractText() ?? "",
                row.StackSize,
                row.PriceLow,                // PriceLow = what a vendor PAYS YOU for it (PriceMid is what they charge)
                row.PriceMid,                // PriceMid = what an NPC shop CHARGES for it
                row.IsUnique);
        }

        infoCache[id] = info;
        return info;
    }

    // The price an NPC shop charges for this item, or 0 if no gil shop sells it. The sheet's
    // PriceMid exists even for items nobody sells, so we also need the set of items that really
    // appear in a shop. IDEA: build a lookup set ONCE (on first use), then every check is O(1).
    private HashSet<uint>? npcSold;

    public uint NpcPriceOf(uint id)
    {
        npcSold ??= BuildNpcSoldSet();
        return npcSold.Contains(id) ? GetInfo(id).ShopPrice : 0;
    }

    private static HashSet<uint> BuildNpcSoldSet()
    {
        var set = new HashSet<uint>();
        try
        {
            // Every row of every gil shop's stock list, collecting the item ids.
            var sheet = Plugin.DataManager.GetSubrowExcelSheet<GilShopItem>();
            foreach (var shop in sheet)
                foreach (var entry in shop)
                    set.Add(entry.Item.RowId);
        }
        catch (Exception ex)
        {
            // Never let a data quirk break the plugin: orange highlighting just switches off.
            Plugin.Log.Warning(ex, "Couldn't read the NPC shop list; the orange highlight is off.");
        }
        return set;
    }

    // Is this a real, market-tradable item? (Untradable items are filtered out when we load.)
    public bool Contains(uint id)
    {
        EnsureLoaded();
        return names!.ContainsKey(id);
    }

    // Turn a TYPED name into exactly one item, for commands like /smotmb add food "iron ore".
    // Rules: an exact name match wins; otherwise a partial match is accepted only if it is
    // UNIQUE; otherwise we explain why not. IDEA: when guessing what a human meant, accept the
    // obvious and refuse the ambiguous. Silently picking one of five matches is how bugs happen.
    public bool TryResolve(string text, out uint id, out string name, out string problem)
    {
        EnsureLoaded();
        id = 0; name = ""; problem = "";

        var q = text.Trim();
        if (q.Length == 0) { problem = "empty item name."; return false; }

        var exact = items!.Where(i => i.Name.Equals(q, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
        if (exact.Count == 1) { id = exact[0].Id; name = exact[0].Name; return true; }

        var partial = items!.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (partial.Count == 1) { id = partial[0].Id; name = partial[0].Name; return true; }

        problem = partial.Count == 0
            ? $"\"{q}\": no tradable item with that name."
            : $"\"{q}\" matches several items, be more specific.";
        return false;
    }

    // Plain substring search, case-insensitive. Fine for ~40k rows.
    // `total` reports how many items matched in all, even though only `max` are returned, so the
    // UI can say "showing 50 of 312". IDEA: return the TOTAL alongside the PAGE. Every paginated
    // API (search engines, REST endpoints) does this so the user knows what they're not seeing.
    public List<(uint Id, string Name)> Search(string query, int max, out int total)
    {
        EnsureLoaded();
        total = 0;
        if (string.IsNullOrWhiteSpace(query)) return new();

        var matches = items!
            .Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Name.Length)    // shorter names first: "Iron Ore" before "Iron Ore Bundle"
            .ThenBy(i => i.Name)
            .ToList();

        total = matches.Count;
        return matches.Take(max).ToList();
    }
}
