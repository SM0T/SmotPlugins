// =====================================================================================
// Shared/UiHelpers.cs  -  SMALL UI PIECES EVERY MODULE CAN REUSE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// IDEA: ONE HELPER, CONSISTENT LOOK. Every "(?)" tooltip in every module comes from the same
// function, so changing how help text looks is a one-place edit, not a hunt through windows.
// =====================================================================================

using System;
using Dalamud.Bindings.ImGui;

namespace SmotPlugins.Shared;

internal static class UiHelpers
{
    // A grey "(?)" after the previous widget; hovering it shows `text` in a wrapped tooltip.
    public static void HelpMarker(string text)
    {
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (!ImGui.IsItemHovered()) return;

        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30f);   // wrap at about 30 characters wide
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    // Grey helper text that wraps instead of running off the window (same as the market board's Hint).
    public static void Hint(string text)
    {
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled(text);
        ImGui.PopTextWrapPos();
    }

    // A checkbox for a value that lives in a PROPERTY (you can't pass a property by `ref`).
    // Calls `set` with the new value when clicked; returns true on the frame it changed.
    public static bool Check(string label, bool current, Action<bool> set, string? help = null)
    {
        var value = current;
        var changed = ImGui.Checkbox(label, ref value);
        if (changed) set(value);
        if (help is not null) HelpMarker(help);
        return changed;
    }
}
