// =====================================================================================
// Windows/HubWindow.cs  -  THE "SETTINGS PAGE" LISTING EVERY MODULE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// ImGui is an IMMEDIATE-MODE UI: there are no button objects that live between frames.
// Every frame, Draw() re-describes the whole UI from scratch ("if there's a button here,
// and it was clicked, do X"). It feels odd at first but it means UI state can't get out of
// sync with your data, because the UI is just a function of the data. React works on the
// same principle (UI = f(state)), just retained instead of immediate.
// =====================================================================================

using System.Numerics;
using Dalamud.Bindings.ImGui;   // NOTE: older Dalamud versions used `using ImGuiNET;` instead
using Dalamud.Interface.Windowing;
using SmotPlugins.Modules;

namespace SmotPlugins;

public sealed class HubWindow : Window
{
    private readonly ModuleManager modules;

    // "###SmotHub" after the title: everything after ### is the window's stable ID, everything
    // before is just the label. Without it, changing the title text would reset the window's
    // saved position/size, because ImGui identifies windows by their title string.
    public HubWindow(ModuleManager modules) : base("Smot's Plugins###SmotHub")
    {
        this.modules = modules;
        Size = new Vector2(420, 260);
        SizeCondition = ImGuiCond.FirstUseEver;   // only apply our size the very first time
    }

    public override void Draw()
    {
        ImGui.TextWrapped("Switch features on or off. Disabled modules cost nothing: no windows, no commands, no network.");
        ImGui.Separator();

        foreach (var module in modules.Modules)
        {
            // Draw() runs every frame, so IsEnabled must be a cheap dictionary lookup.
            var enabled = modules.IsEnabled(module);

            // The "##id" suffix is an invisible ID so two checkboxes with the same label can't clash.
            if (ImGui.Checkbox($"{module.Name}##{module.Id}", ref enabled))
                modules.SetEnabled(module, enabled);   // fires only on the frame the user clicks

            ImGui.TextDisabled(module.Description);

            if (modules.IsRunning(module))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Open##{module.Id}"))
                    module.Open();
            }

            // Surface a module's crash message instead of failing silently.
            var error = modules.GetError(module);
            if (error != null)
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), $"Error: {error}");

            ImGui.Spacing();
        }
    }
}
