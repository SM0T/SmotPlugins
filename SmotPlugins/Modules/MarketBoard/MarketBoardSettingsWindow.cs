// =====================================================================================
// Modules/MarketBoard/MarketBoardSettingsWindow.cs  -  SETTINGS FOR THIS MODULE ONLY
// Opened from the "Settings" button in the market window or with /smotmb settings.
// It doesn't know how the main window works. It just calls two callbacks when a setting
// changes. IDEA: CALLBACKS (Action) decouple things: this window says "something changed"
// and whoever cares reacts. Same idea as events in UI frameworks or webhooks between services.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class MarketBoardSettingsWindow : Window
{
    private readonly Configuration config;
    private readonly WorldDirectory directory;
    private readonly Action<int, int> onMaxRowsChanged;   // (oldRows, newRows)
    private readonly Action onOutlierRangeChanged;

    private MarketBoardSettings S => config.MarketBoard;

    public MarketBoardSettingsWindow(Configuration config, WorldDirectory directory,
        Action<int, int> onMaxRowsChanged, Action onOutlierRangeChanged)
        : base("Market Board Settings###SmotMarketBoardSettings")
    {
        this.config = config;
        this.directory = directory;
        this.onMaxRowsChanged = onMaxRowsChanged;
        this.onOutlierRangeChanged = onOutlierRangeChanged;

        Size = new Vector2(440, 330);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        directory.Tick();   // loads the lists on first open, applies results when they arrive

        // ---- Where to look up prices ---------------------------------------------------
        ImGui.TextUnformatted("Where to look up prices");
        ImGui.Separator();

        // IDEA: CASCADING DROPDOWNS. Each level's options depend on the level above, and picking
        // a higher level resets everything below it (changing region makes the old data center
        // meaningless). The data is a tree: region > data center > world.
        if (Combo("Region##region", S.Region, null, directory.Regions(), out var region))
        {
            S.Region = region; S.DataCenter = ""; S.World = "";
            config.Save();
        }

        if (Combo("Data center##dc", S.DataCenter, "(whole region)", directory.DataCentersIn(S.Region), out var dc))
        {
            S.DataCenter = dc; S.World = "";
            config.Save();
        }

        // A world only makes sense once a data center is chosen, so grey it out until then.
        ImGui.BeginDisabled(S.DataCenter.Length == 0);
        if (Combo("World##world", S.World, "(whole data center)", directory.WorldsIn(S.DataCenter), out var world))
        {
            S.World = world;
            config.Save();
        }
        ImGui.EndDisabled();

        // The resolved rule, shown in plain words so there's no guessing what Refresh will use.
        ImGui.TextDisabled($"Prices will use: {S.ResolveScope()}");

        if (directory.Loading) ImGui.TextDisabled("Loading world list...");
        if (directory.Error is { } err)
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), $"Couldn't load the world list: {err}");

        ImGui.BeginDisabled(directory.Loading);
        if (ImGui.Button("Reload world list")) directory.Reload();
        ImGui.EndDisabled();

        // ---- Display -------------------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Display");
        ImGui.Separator();

        var rows = S.MaxRows;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt("Max rows shown##rows", ref rows, 3, 30))
        {
            var old = S.MaxRows;
            S.MaxRows = rows;
            onMaxRowsChanged(old, rows);      // the main window grows/shrinks by the difference
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();   // save when the drag ENDS, not every frame

        // ---- Price filtering -----------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Price filtering");
        ImGui.Separator();

        var range = S.OutlierRange;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("Outlier range##range", ref range, 1.5f, 10f, "%.1fx"))
        {
            S.OutlierRange = range;
            onOutlierRangeChanged();          // recalculates from data we already have: no new requests
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
        ImGui.TextDisabled("Listings more than this many times above or below the median price are ignored.");
        ImGui.TextDisabled("Lower = stricter. Higher = keeps more of a fast-falling market.");
    }

    // A reusable dropdown. `noneLabel` (if given) adds a first choice that means "not set".
    // Returns true on the frame the user picks something, with the pick in `chosen`.
    // IDEA: three dropdowns that differ only in data are one function called three times.
    private static bool Combo(string label, string current, string? noneLabel,
        IReadOnlyList<string> options, out string chosen)
    {
        chosen = current;
        var changed = false;
        var preview = current.Length > 0 ? current : (noneLabel ?? "(choose)");

        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo(label, preview))
        {
            if (noneLabel != null && ImGui.Selectable(noneLabel, current.Length == 0))
            { chosen = ""; changed = true; }

            foreach (var o in options)
                if (ImGui.Selectable(o, o == current))
                { chosen = o; changed = true; }

            ImGui.EndCombo();
        }
        return changed;
    }
}
