using System;
using System.Collections.Generic;

namespace SmotPlugins
{
    // ---- Market board module settings ------------------------------------------------------

    public sealed class MarketBoardSettings
    {
        // CHANGED: one free-text "Scope" became three fields. Old saves still load fine: the
        // serializer ignores the leftover "Scope" value in the file, and these fall back to defaults.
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

        // CHANGED: the item list has ONE fixed height (this many rows). Fewer items leave blank
        // space, more items scroll. The old Max/Min pair could never be jump-free (see the reply
        // that came with this change), so they were merged. Old saved values are simply ignored.
        public int ListRows { get; set; } = 8;

        // Height (in rows) of the search results list in the edit area.
        public int EditRows { get; set; } = 5;

        // Search shows at most this many matches (scrollable). Typing more narrows it.
        public int MaxSearchResults { get; set; } = 50;

        // Refresh skips items fetched more recently than this. Be kind to Universalis.
        public int RefreshCooldownSeconds { get; set; } = 120;

        // Listings priced more than this many times above/below the median are ignored as outliers.
        // Lower = stricter. Higher = keeps more of a fast-moving market.
        public float OutlierRange { get; set; } = 4f;

        public List<ItemGroup> Groups { get; set; } = new();
        public int SelectedGroup { get; set; }

        // IDEA: CACHE WITH AN EXPIRY. The region/DC/world list almost never changes, so we fetch it
        // once, store it here, and only refetch when it's missing or older than 30 days.
        public List<DataCenterEntry> Directory { get; set; } = new();
        public DateTimeOffset DirectoryFetchedAt { get; set; }
    }

    public sealed class DataCenterEntry
    {
        public string Name { get; set; } = "";
        public string Region { get; set; } = "";
        public List<string> Worlds { get; set; } = new();
    }

    public sealed class ItemGroup
    {
        public string Name { get; set; } = "New group";

        // We store only item IDs (numbers), never names. IDEA: store the stable identifier and look
        // up the display data when needed. Names can change or be localized; ids don't.
        public List<uint> ItemIds { get; set; } = new();
    }
}
