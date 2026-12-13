// =====================================================================================
// Modules/MarketBoard/Data/GroupManager.cs  -  ALL GROUP OPERATIONS IN ONE PLACE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Groups are changed from the window, from chat commands, from the chat listener and from
// imports. IDEA: when several callers need the same operation, give it ONE home. Validation
// rules (no blank names, no duplicates) then can't drift apart. Each method returns
// (success, message) so the caller decides how to show it: the window shows text, a command
// prints a chat line.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class GroupManager
{
    private readonly Configuration config;
    private readonly ItemCatalog catalog;
    private MarketBoardSettings S => config.MarketBoard;

    public GroupManager(Configuration config, ItemCatalog catalog)
    {
        this.config = config;
        this.catalog = catalog;
    }

    // ---- Lookup --------------------------------------------------------------------------
    private int Find(string name) =>
        S.Groups.FindIndex(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public ItemGroup? Get(string name)
    {
        var i = Find(name.Trim());
        return i < 0 ? null : S.Groups[i];
    }

    public int IndexOf(ItemGroup group) => S.Groups.IndexOf(group);

    public ItemGroup? Selected =>
        S.Groups.Count == 0 ? null : S.Groups[Math.Clamp(S.SelectedGroup, 0, S.Groups.Count - 1)];

    // ---- Create / delete / rename ----------------------------------------------------------
    public (bool Ok, string Message) Create(string rawName)
    {
        var name = rawName.Trim();
        if (name.Length == 0) return (false, "Give the group a name.");
        if (Find(name) >= 0) return (false, $"A group named \"{name}\" already exists.");

        S.Groups.Add(new ItemGroup { Name = name });
        S.SelectedGroup = S.Groups.Count - 1;     // jump to the new group
        config.Save();
        return (true, $"Created group \"{name}\".");
    }

    public (bool Ok, string Message) Delete(string rawName)
    {
        var i = Find(rawName.Trim());
        return i < 0
            ? (false, $"No group named \"{rawName.Trim()}\".")
            : (true, $"Deleted group \"{DeleteAt(i)}\".");
    }

    // Returns the deleted group's name (handy for messages).
    public string DeleteAt(int index)
    {
        var name = S.Groups[index].Name;
        S.Groups.RemoveAt(index);

        // Deleting a group ABOVE the selected one shifts everything down by one, so the selected
        // index must follow. (Classic off-by-one trap.)
        if (index < S.SelectedGroup) S.SelectedGroup--;
        S.SelectedGroup = Math.Clamp(S.SelectedGroup, 0, Math.Max(0, S.Groups.Count - 1));

        config.Save();
        return name;
    }

    public (bool Ok, string Message) Rename(int index, string rawNewName)
    {
        var newName = rawNewName.Trim();
        if (newName.Length == 0) return (false, "Give the group a new name.");

        // Renaming "food" to "Food" is fine (same group); renaming onto ANOTHER group's name is not.
        var existing = Find(newName);
        if (existing >= 0 && existing != index) return (false, $"A group named \"{newName}\" already exists.");

        var old = S.Groups[index].Name;
        S.Groups[index].Name = newName;
        config.Save();
        return (true, $"Renamed \"{old}\" to \"{newName}\".");
    }

    public (bool Ok, string Message) Rename(string oldName, string newName)
    {
        var i = Find(oldName.Trim());
        return i < 0 ? (false, $"No group named \"{oldName.Trim()}\".") : Rename(i, newName);
    }

    // ---- Adding items ----------------------------------------------------------------------
    // Adds ids not already present; returns how many were actually new.
    public int AddItems(ItemGroup group, IEnumerable<uint> ids)
    {
        var added = 0;
        foreach (var id in ids)
        {
            if (group.ItemIds.Contains(id)) continue;
            group.ItemIds.Add(id);
            added++;
        }
        if (added > 0) config.Save();
        return added;
    }

    // "iron ore, copper ore" -> items, matched by NAME. Returns how many were added plus a list
    // of human-readable problems for the names that couldn't be matched.
    public (int Added, List<string> Problems) AddByNames(ItemGroup group, string commaSeparated)
    {
        var added = 0;
        var problems = new List<string>();
        foreach (var raw in commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!catalog.TryResolve(raw, out var id, out _, out var problem)) { problems.Add(problem); continue; }
            added += AddItems(group, new[] { id });
        }
        return (added, problems);
    }

    // ---- Sharing ---------------------------------------------------------------------------
    // Builds a NEW group from a share code. If the name is taken we add " (2)", " (3)"...
    // rather than overwriting someone's existing list.
    public (bool Ok, string Message) Import(string code)
    {
        if (!GroupShare.TryImport(code, catalog, out var name, out var ids, out var note))
            return (false, note);

        var unique = name;
        for (var n = 2; Find(unique) >= 0; n++) unique = $"{name} ({n})";

        var group = new ItemGroup { Name = unique, ItemIds = ids };
        S.Groups.Add(group);
        S.SelectedGroup = S.Groups.Count - 1;
        config.Save();

        var message = $"Imported \"{unique}\" with {ids.Count} item{(ids.Count == 1 ? "" : "s")}.";
        return (true, note.Length > 0 ? $"{message} {note}" : message);
    }
}
