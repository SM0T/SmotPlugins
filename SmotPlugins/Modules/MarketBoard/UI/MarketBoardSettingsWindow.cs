// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardSettingsWindow.cs  -  SETTINGS FOR THIS MODULE ONLY
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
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
using SmotPlugins.Shared;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class MarketBoardSettingsWindow : Window
{
    private readonly Configuration config;
    private readonly WorldDirectory directory;
    private readonly HotkeyService hotkeys;
    private readonly Action onLayoutChanged;          // any setting that changes the window's height
    private readonly Action onOutlierRangeChanged;

    private MarketBoardSettings S => config.MarketBoard;

    public MarketBoardSettingsWindow(Configuration config, WorldDirectory directory, HotkeyService hotkeys,
        Action onLayoutChanged, Action onOutlierRangeChanged)
        : base("Market Board Settings###SmotMarketBoardSettings")
    {
        this.config = config;
        this.directory = directory;
        this.hotkeys = hotkeys;
        this.onLayoutChanged = onLayoutChanged;
        this.onOutlierRangeChanged = onOutlierRangeChanged;

        Size = new Vector2(480, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        directory.Tick();   // loads the lists on first open, applies results when they arrive

        // ---- Where to look up prices ---------------------------------------------------
        ImGui.TextUnformatted("Where to look up prices");
        ImGui.Separator();

        // IDEA: CASCADING DROPDOWNS. Each level's options depend on the level above, and picking
        // a higher level resets everything below it. The data is a tree: region > DC > world.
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

        ImGui.BeginDisabled(S.DataCenter.Length == 0);
        if (Combo("World##world", S.World, "(whole data center)", directory.WorldsIn(S.DataCenter), out var world))
        {
            S.World = world;
            config.Save();
        }
        ImGui.EndDisabled();

        ImGui.TextDisabled($"Prices will use: {S.ResolveScope()}");

        if (directory.Loading) ImGui.TextDisabled("Loading world list...");
        if (directory.Error is { } err)
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), $"Couldn't load the world list: {err}");

        ImGui.BeginDisabled(directory.Loading);
        if (ImGui.Button("Reload world list")) directory.Reload();
        ImGui.EndDisabled();

        // ---- Layout --------------------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Layout");
        ImGui.Separator();

        // One list-height setting: the item list is ALWAYS this many rows
        // tall (blank when you have fewer items, scrolling when you have more), so nothing below
        // it ever moves and the window is always sized for exactly what's in it.
        if (IntSlider("List height##listrows", S.ListRows, 3, 30, out var listRows))
        {
            S.ListRows = listRows;
            onLayoutChanged();
        }
        UiHelpers.Hint("How many rows tall the item list is. Fewer items leave blank space, more items scroll.");

        if (IntSlider("Search results rows##editrows", S.EditRows, 3, 15, out var editRows))
        {
            S.EditRows = editRows;
            onLayoutChanged();
        }
        UiHelpers.Hint("Height of the search results list.");

        if (IntSlider("Max search results##maxsearch", S.MaxSearchResults, 10, 500, out var maxSearch))
            S.MaxSearchResults = maxSearch;
        UiHelpers.Hint("Extra matches are cut off; type more letters to narrow the search.");

        // ---- Prices --------------------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Prices");
        ImGui.Separator();

        var range = S.OutlierRange;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("Outlier range##range", ref range, 1.5f, 10f, "%.1fx"))
        {
            S.OutlierRange = range;
            onOutlierRangeChanged();          // recalculates from data we already have: no new requests
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
        UiHelpers.Hint("Listings this many times above/below the median are ignored. Higher keeps more of a falling market.");

        // Floor of 30s: below that you'd mostly be re-downloading identical data from a free service.
        if (IntSlider("Refresh cooldown##cooldown", S.RefreshCooldownSeconds, 30, 900, out var cooldown, "%d s"))
            S.RefreshCooldownSeconds = cooldown;
        UiHelpers.Hint("Refresh skips items fetched more recently than this.");

        // ---- Hotkeys -------------------------------------------------------------------
        ImGui.Spacing();
        ImGui.TextUnformatted("Hotkeys");
        ImGui.Separator();

        var lookupOn = S.LookupHotkeyEnabled;
        if (ImGui.Checkbox("Look up the hovered item with a hotkey##lookupon", ref lookupOn))
        {
            S.LookupHotkeyEnabled = lookupOn;
            config.Save();
        }

        BindingRow("Lookup key", S.LookupKey, HotkeyTarget.Lookup, () => S.LookupKey = KeyBinding.DefaultLookup());
        BindingRow("Show buyer fee (hold)", S.FeeKey, HotkeyTarget.Fee, () => S.FeeKey = KeyBinding.DefaultFee());
        UiHelpers.Hint("Click Change, then press the key or combination you want, for example Ctrl+K. To use a modifier on its own (like Shift), press it and let go. Esc cancels. The game still receives the keys you press, and the lookup key does not stop the game from using it too.");
    }

    // One row: the label, the current binding, and Change / Reset buttons.
    private void BindingRow(string label, KeyBinding current, HotkeyTarget target, Action reset)
    {
        var capturing = hotkeys.Capturing == target;

        ImGui.TextUnformatted($"{label}:");
        ImGui.SameLine();
        if (capturing) ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), "press a key...");
        else ImGui.TextUnformatted(current.Describe());

        ImGui.SameLine();
        if (capturing)
        {
            if (ImGui.SmallButton($"Cancel##cap{target}")) hotkeys.CancelCapture();
        }
        else if (ImGui.SmallButton($"Change##cap{target}")) hotkeys.BeginCapture(target);

        ImGui.SameLine();
        if (ImGui.SmallButton($"Reset##rst{target}"))
        {
            hotkeys.CancelCapture();
            reset();
            config.Save();
        }
    }


    // A slider that saves when the drag ENDS (not 60 times a second while dragging).
    // Returns true on every frame the value changes; the new value comes back in `result`.
    private bool IntSlider(string label, int value, int min, int max, out int result, string format = "%d")
    {
        result = value;
        ImGui.SetNextItemWidth(200);
        var changed = ImGui.SliderInt(label, ref result, min, max, format);
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
        return changed;
    }

    // A reusable dropdown. `noneLabel` (if given) adds a first choice that means "not set".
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
