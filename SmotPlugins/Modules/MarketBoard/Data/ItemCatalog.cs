// =====================================================================================
// Modules/MarketBoard/ItemCatalog.cs  -  ITEM NAMES FROM THE GAME'S OWN DATA FILES
// The game ships its data as "Excel sheets" (tables). Dalamud exposes them through
// IDataManager, using a library called Lumina. The Item sheet has one row per item:
// id, name, whether it can be sold, and much more. We read it once and keep a search index.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;   // NOTE: older Dalamud versions used Lumina.Excel.GeneratedSheets

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class ItemCatalog
{
    private List<(uint Id, string Name)>? items;
    private Dictionary<uint, string>? names;

    // IDEA: LAZY INITIALIZATION. Loading ~40k rows costs a moment, and many sessions never
    // search for items at all. So we build the index the first time someone asks and reuse
    // it after. "Don't pay for it until you use it" shows up in caches, DB connections, DI.
    private void EnsureLoaded()
    {
        if (items != null) return;

        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        items = new List<(uint, string)>();
        names = new Dictionary<uint, string>();

        foreach (var row in sheet)
        {
            if (row.IsUntradable) continue;                 // can't be on the market board, skip
            var name = row.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) continue;  // lots of placeholder rows have empty names
            items.Add((row.RowId, name));
            names[row.RowId] = name;
        }
    }

    public string NameOf(uint id)
    {
        EnsureLoaded();
        return names!.TryGetValue(id, out var n) ? n : $"Item #{id}";
    }

    // Plain substring search, case-insensitive. Fine for ~40k rows.
    // IDEA: if this ever felt slow you'd reach for an index (trie, n-gram, or a search lib).
    // But measure first: "premature optimization is the root of all evil" is advice about exactly this.
    public List<(uint Id, string Name)> Search(string query, int max)
    {
        EnsureLoaded();
        if (string.IsNullOrWhiteSpace(query)) return new();

        return items!
            .Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Name.Length)    // shorter names first: "Iron Ore" before "Iron Ore Bundle"
            .Take(max)
            .ToList();
    }
}
