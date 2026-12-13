// =====================================================================================
// Configuration.cs  -  EVERYTHING THAT SURVIVES A RESTART
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Dalamud serializes this object to JSON in its plugin config folder. Rules of thumb:
//   * public get/set properties only (that's what the serializer sees)
//   * a parameterless constructor (the serializer builds the object, then fills it)
//   * only plain data: numbers, strings, lists, dictionaries, nested plain classes
// =====================================================================================

using Dalamud.Configuration;
using System.Collections.Generic;

namespace SmotPlugins;

[System.Serializable]
public sealed class Configuration : IPluginConfiguration
{
    // IDEA: SCHEMA VERSIONING. Every saved-data format eventually changes. Storing a version
    // number in the file lets future code say "this is v1, upgrade it to v2" instead of
    // crashing on old data. Databases call these "migrations". Cheap now, painful to add later.
    public int Version { get; set; } = 1;

    // Module id -> enabled? Missing key = never touched = off.
    public Dictionary<string, bool> EnabledModules { get; set; } = [];

    // IDEA: each module owns ONE nested settings object. The hub doesn't know what's inside.
    public MarketBoardSettings MarketBoard { get; set; } = new();
    public TimerSettings Timers { get; set; } = new();

    public static Configuration Load()
    {
        return Plugin.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
