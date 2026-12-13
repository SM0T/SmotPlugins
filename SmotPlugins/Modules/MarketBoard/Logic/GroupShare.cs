// =====================================================================================
// Modules/MarketBoard/Logic/GroupShare.cs  -  SHARE CODES FOR GROUPS
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// A share code is one line of text that holds a group's name and item ids, so you can paste
// it to a friend in Discord and they can import it. Format:  SMOTMB1:<url-safe base64>
//
// IDEA: VERSION PREFIX. "SMOTMB1" says "format version 1". If the format ever changes, v2 gets a
// new prefix and old codes still import. IDEA: BASE64 so the text is chat/Discord-safe no
// matter what characters are in the group name (quotes, spaces, emoji, anything).
//
// IDEA: IMPORTED DATA IS UNTRUSTED INPUT. A stranger wrote that code. So we cap its size, decode
// defensively, keep only ids that are real tradable items, clean the name, and never crash on
// garbage. Same mindset as validating any request that arrives at the API.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SmotPlugins.Modules.MarketBoard;

internal static class GroupShare
{
    private const string Prefix = "SMOTMB1:";
    private const int MaxChars = 8000;
    private const int MaxItems = 300;
    private const int MaxNameLength = 64;

    public static string Export(ItemGroup group)
    {
        var text = group.Name + "\n" + string.Join(',', group.ItemIds);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');   // URL-safe variant, no padding
        return Prefix + b64;
    }

    // On failure, `message` says why. On success, `message` may carry a note ("3 items skipped").
    public static bool TryImport(string code, ItemCatalog catalog,
        out string name, out List<uint> ids, out string message)
    {
        name = "";
        ids = new List<uint>();
        message = "";

        // Chat and Discord love to add spaces and line breaks. Strip all whitespace first.
        var c = new string((code ?? "").Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        if (c.Length > MaxChars) { message = "That code is too long to be a group."; return false; }
        if (!c.StartsWith(Prefix, StringComparison.Ordinal))
        {
            message = "That doesn't look like a Smot's Market Board share code.";
            return false;
        }

        string text;
        try
        {
            var b64 = c[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');   // restore the padding we trimmed
            text = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        }
        catch (FormatException)
        {
            message = "The code is damaged (couldn't decode it).";
            return false;
        }

        var parts = text.Split('\n', 2);
        if (parts.Length != 2) { message = "The code is damaged (no item list)."; return false; }

        var cleanName = new string(parts[0].Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (cleanName.Length > MaxNameLength) cleanName = cleanName[..MaxNameLength];
        name = cleanName.Length == 0 ? "Imported group" : cleanName;

        var skipped = 0;
        foreach (var token in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Keep only numbers that are real tradable items. Anything else is junk or untradable.
            if (!uint.TryParse(token, out var id) || !catalog.Contains(id)) { skipped++; continue; }
            if (!ids.Contains(id)) ids.Add(id);
            if (ids.Count >= MaxItems) break;
        }

        if (ids.Count == 0) { message = "No usable items in that code."; return false; }
        if (skipped > 0) message = $"{skipped} unknown or untradable item{(skipped == 1 ? " was" : "s were")} skipped.";
        return true;
    }
}
