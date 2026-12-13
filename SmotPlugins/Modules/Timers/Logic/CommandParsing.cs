// =====================================================================================
// Modules/Timers/Logic/CommandParsing.cs  -  PICKING CHAT COMMANDS APART
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Kept apart from TimerModule on purpose: these are plain text-in, values-out functions with
// no game access, so they can be tested without launching FFXIV.
// =====================================================================================

using System;
using System.Globalization;

namespace SmotPlugins.Modules.Timers;

public static class CommandParsing
{
    // "5m tea time" -> first = "5m", rest = "tea time". Used to peel off the subcommand and the duration.
    public static void SplitFirst(string text, out string first, out string rest)
    {
        text = text.Trim();
        var space = text.IndexOf(' ');
        first = space < 0 ? text : text[..space];
        rest = space < 0 ? "" : text[(space + 1)..].Trim();
    }

    // "\"tea time\"" -> tea time. Quotes are optional where a name is the last thing on the line.
    public static string Unquote(string text)
    {
        text = text.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') return text[1..^1].Trim();
        return text;
    }

    // The part of `loop <duration> [name] [count]` after the duration. RULES:
    //   * a quoted name comes first, so a name may end in a number:  "round 2" 5
    //   * otherwise, a whole number as the LAST word is the run count, the rest is the name
    // Names can never be only digits (TimerEngine.ValidateName), so a trailing number is never a name.
    public static bool TryParseLoopTail(string tail, out string name, out int count, out string error)
    {
        name = "";
        count = 0;
        error = "";
        tail = tail.Trim();
        if (tail.Length == 0) return true;

        string countText;
        if (tail[0] == '"')
        {
            var close = tail.IndexOf('"', 1);
            if (close < 0) { name = tail[1..].Trim(); return true; }   // a missing closing quote is forgiven
            name = tail[1..close].Trim();
            countText = tail[(close + 1)..].Trim();
            if (countText.Length == 0) return true;
        }
        else
        {
            var space = tail.LastIndexOf(' ');
            var last = space < 0 ? tail : tail[(space + 1)..];
            if (!IsDigits(last)) { name = tail; return true; }         // no count given: it's all name
            name = space < 0 ? "" : tail[..space].Trim();
            countText = last;
        }

        if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1 || count > 100000)
        {
            error = "The number of runs must be a whole number from 1 to 100000.";
            return false;
        }
        return true;
    }

    // "tea time > coffee" -> target = "tea time", newName = "coffee". Same > separator as /smotmb rename.
    public static bool TrySplitRename(string text, out string target, out string newName)
    {
        var parts = text.Split('>', 2, StringSplitOptions.TrimEntries);
        target = Unquote(parts[0]);
        newName = parts.Length == 2 ? Unquote(parts[1]) : "";
        return parts.Length == 2 && target.Length > 0 && newName.Length > 0;
    }

    private static bool IsDigits(string s)
    {
        if (s.Length == 0) return false;
        foreach (var c in s) if (c < '0' || c > '9') return false;
        return true;
    }
}
