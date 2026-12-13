// =====================================================================================
// Modules/MarketBoard/MarketBoardSettings.cs  -  THE MARKET BOARD'S SAVED SETTINGS
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// These plain classes hang off Configuration.MarketBoard (see Configuration.cs). They live in
// their own file so Configuration.cs stays the small hub-level file. Keep the namespace as
// SmotPlugins: Dalamud is believed to save type names in the config JSON, so changing a class's
// namespace could break existing saves (moving the FILE is always safe).
// Rules for anything saved: public get/set properties, a parameterless constructor, plain data.
// =====================================================================================

using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Keys;

namespace SmotPlugins;

// ---- Market board module settings ------------------------------------------------------

public sealed class MarketBoardSettings
{
    // Where to look prices up. The most specific one that is set wins (see ResolveScope). An old
    // save's single free-text "Scope" value is ignored by the serializer, and these simply fall
    // back to their defaults.
    public string Region { get; set; } = "North-America";
    public string DataCenter { get; set; } = "";   // "" = search the whole region
    public string World { get; set; } = "";        // "" = search the whole data center

    // IDEA: put a rule that several places need into ONE method. "Most specific wins" lives
    // here, so the window, the fetch code and any future module can never disagree about it.
    // It's a method (not a property) so the serializer doesn't try to save it.
    public string ResolveScope() =>
        World.Length > 0 ? World
        : DataCenter.Length > 0 ? DataCenter
        : Region;

    // The item list is always exactly this many rows tall: fewer items leave blank space, more
    // items scroll. One fixed height is what keeps the layout from jumping (a separate min/max
    // pair can't do that). Values saved by older versions are ignored.
    public int ListRows { get; set; } = 8;

    // Height (in rows) of the search results list in the edit area.
    public int EditRows { get; set; } = 5;

    // Search shows at most this many matches (scrollable). Typing more narrows it.
    public int MaxSearchResults { get; set; } = 50;

    // Refresh skips items fetched more recently than this. Be kind to Universalis.
    public int RefreshCooldownSeconds { get; set; } = 120;

    // Detail view, buy table: show what you'd really PAY (price plus the buyer fee) instead of
    // the listed price. Holding the fee key flips this temporarily.
    public bool ShowFees { get; set; }

    // Hover an item in the game and press this to open its market details.
    public bool LookupHotkeyEnabled { get; set; } = true;
    public KeyBinding LookupKey { get; set; } = KeyBinding.DefaultLookup();
    public KeyBinding FeeKey { get; set; } = KeyBinding.DefaultFee();

    // Listings priced more than this many times above/below the median are ignored as outliers.
    // Lower = stricter. Higher = keeps more of a fast-moving market.
    public float OutlierRange { get; set; } = 4f;

    public List<ItemGroup> Groups { get; set; } = [];
    public int SelectedGroup { get; set; }

    // IDEA: CACHE WITH AN EXPIRY. The region/DC/world list almost never changes, so we fetch it
    // once, store it here, and only refetch when it's missing or older than 30 days.
    public List<DataCenterEntry> Directory { get; set; } = [];
    public DateTimeOffset DirectoryFetchedAt { get; set; }
}

// A key plus optional modifiers, e.g. Tab, or Ctrl+Alt+K, or just Shift (Key = 0, modifier-only).
// IDEA: store the key as a plain int, not Dalamud's VirtualKey enum. Saved files then don't depend
// on how a library names or numbers its enum, only on the Windows virtual-key code itself.
public sealed class KeyBinding
{
    public int Key { get; set; }          // Windows virtual-key code; 0 = no main key (modifier-only)
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }

    public static KeyBinding DefaultLookup() => new() { Key = (int)VirtualKey.TAB };
    public static KeyBinding DefaultFee() => new() { Shift = true };

    // "Ctrl+Alt+K", "Tab", "Shift"...
    public string Describe()
    {
        var parts = new List<string>();
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Key != 0) parts.Add(KeyName(Key));
        return parts.Count == 0 ? "(none)" : string.Join("+", parts);
    }

    private static string KeyName(int code)
    {
        var name = ((VirtualKey)code).ToString();            // "TAB", "A", "N1", "F5"...
        if (name.Length > 0 && char.IsDigit(name[0])) return $"Key {code}";      // an unnamed code
        if (name.Length == 2 && name[0] == 'N' && char.IsDigit(name[1])) return name[1..];   // N1 -> 1
        return name.Length <= 1 ? name : char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant();   // TAB -> Tab
    }
}

public sealed class DataCenterEntry
{
    public string Name { get; set; } = "";
    public string Region { get; set; } = "";
    public List<string> Worlds { get; set; } = [];
}

public sealed class ItemGroup
{
    public string Name { get; set; } = "New group";

    // We store only item IDs (numbers), never names. IDEA: store the stable identifier and look
    // up the display data when needed. Names can change or be localized; ids don't.
    public List<uint> ItemIds { get; set; } = [];
}
