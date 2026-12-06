// =====================================================================================
// Configuration.cs  -  EVERYTHING THAT SURVIVES A RESTART
// Dalamud serializes this object to JSON in its plugin config folder. Rules of thumb:
//   * public get/set properties only (that's what the serializer sees)
//   * a parameterless constructor (the serializer builds the object, then fills it)
//   * only plain data: numbers, strings, lists, dictionaries, nested plain classes
// =====================================================================================

using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace SmotPlugins;

[System.Serializable]
public sealed class Configuration : IPluginConfiguration
{
    // IDEA: SCHEMA VERSIONING. Every saved-data format eventually changes. Storing a version
    // number in the file lets future code say "this is v1, upgrade it to v2" instead of
    // crashing on old data. Databases call these "migrations". Cheap now, painful to add later.
    public int Version { get; set; } = 1;

    // Module id -> enabled? Missing key = never touched = off.
    public Dictionary<string, bool> EnabledModules { get; set; } = new();

    // IDEA: each module owns ONE nested settings object. The hub doesn't know what's inside.
    public MarketBoardSettings MarketBoard { get; set; } = new();

    public static Configuration Load()
    {
        return Plugin.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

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

    // How many item rows show before the table starts scrolling.
    public int MaxRows { get; set; } = 8;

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
