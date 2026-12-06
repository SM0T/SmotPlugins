// =====================================================================================
// Modules/MarketBoard/GroupManager.cs  -  CREATE / DELETE GROUPS IN ONE PLACE
// Groups can now be created or deleted from three places: the edit panel, the dropdown's
// delete button, and chat commands. IDEA: when two or more callers need the same operation,
// give it ONE home. Validation rules (no blank names, no duplicates) then can't drift apart.
// Each method returns (success, message) so the caller decides how to show it: the window
// shows text, the chat command prints a chat line.
// =====================================================================================

using System;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class GroupManager
{
    private readonly Configuration config;
    private MarketBoardSettings S => config.MarketBoard;

    public GroupManager(Configuration config) => this.config = config;

    private int Find(string name) =>
        S.Groups.FindIndex(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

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

        // Keep the selection pointing at a sensible group. Deleting a group ABOVE the selected
        // one shifts everything down by one, so the index must follow. (Classic off-by-one trap.)
        if (index < S.SelectedGroup) S.SelectedGroup--;
        S.SelectedGroup = Math.Clamp(S.SelectedGroup, 0, Math.Max(0, S.Groups.Count - 1));

        config.Save();
        return name;
    }
}
