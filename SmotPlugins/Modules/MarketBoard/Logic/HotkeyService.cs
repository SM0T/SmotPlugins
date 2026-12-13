// =====================================================================================
// Modules/MarketBoard/Logic/HotkeyService.cs  -  GLOBAL HOTKEYS (and re-binding them)
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Watches the keyboard once per frame and does two jobs:
//   * LOOKUP key: pressed while hovering an item in the game -> open that item's market details.
//   * FEE key: HELD -> the detail window shows prices including the buyer fee.
// It also powers "Change" buttons: capture mode records whatever you press next.
//
// IDEA: POLL, DON'T SUBSCRIBE. The game doesn't tell plugins "a key was pressed"; it keeps a table
// of which keys are down right now. So once per frame we look at the table, and detect a PRESS
// by comparing with last frame: "down now, wasn't down before". Games work this way: input is
// state you sample, not events you wait for.
//
// NOTE: this does NOT block the key from reaching the game. Tab still cycles your target.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Keys;

namespace SmotPlugins.Modules.MarketBoard;

internal enum HotkeyTarget { None, Lookup, Fee }

internal sealed class HotkeyService
{
    private static readonly VirtualKey[] CtrlKeys = { VirtualKey.CONTROL, VirtualKey.LCONTROL, VirtualKey.RCONTROL };
    private static readonly VirtualKey[] AltKeys = { VirtualKey.MENU, VirtualKey.LMENU, VirtualKey.RMENU };       // MENU = the Alt key
    private static readonly VirtualKey[] ShiftKeys = { VirtualKey.SHIFT, VirtualKey.LSHIFT, VirtualKey.RSHIFT };

    private readonly Configuration config;
    private readonly Action<uint> onLookup;            // called with the hovered item's id
    private MarketBoardSettings S => config.MarketBoard;

    private bool lookupWasDown;                        // what the lookup key looked like last frame

    public bool FeeHeld { get; private set; }

    // ---- Re-binding ("press the key you want") ---------------------------------------
    public HotkeyTarget Capturing { get; private set; }
    private readonly HashSet<VirtualKey> ignoreUntilReleased = new();
    private bool capCtrl, capAlt, capShift, capSawModifier;

    public HotkeyService(Configuration config, Action<uint> onLookup)
    {
        this.config = config;
        this.onLookup = onLookup;
    }

    // Called once per frame (hooked to the UI draw event by the module).
    public void Tick()
    {
        if (Capturing != HotkeyTarget.None)
        {
            // While re-binding, the normal hotkeys sleep. lookupWasDown = true makes sure that if
            // you finish by pressing the lookup key itself, releasing it later doesn't count as a press.
            FeeHeld = false;
            lookupWasDown = true;
            CaptureTick();
            return;
        }

        FeeHeld = IsActive(S.FeeKey);

        var down = S.LookupHotkeyEnabled && IsActive(S.LookupKey);
        if (down && !lookupWasDown) TriggerLookup();     // an up -> down change = a press
        lookupWasDown = down;
    }

    private void TriggerLookup()
    {
        // 0 means "the mouse isn't over an item right now", so pressing Tab in a fight does nothing.
        var hovered = Plugin.GameGui.HoveredItem;
        if (hovered == 0) return;
        onLookup(ItemIds.Normalize(hovered));
    }

    // ---- Is a binding currently held? -----------------------------------------------------
    // The modifiers must match EXACTLY: a "Tab" binding does not fire for Shift+Tab, and a
    // "Ctrl+K" binding does not fire for Ctrl+Shift+K. That lets you have both without clashes.
    private bool IsActive(KeyBinding b)
    {
        var (ctrl, alt, shift) = Mods();
        if (b.Ctrl != ctrl || b.Alt != alt || b.Shift != shift) return false;
        if (b.Key == 0) return ctrl || alt || shift;        // modifier-only binding (and not an empty one)
        return IsDown((VirtualKey)b.Key);
    }

    private static (bool Ctrl, bool Alt, bool Shift) Mods() =>
        (CtrlKeys.Any(IsDown), AltKeys.Any(IsDown), ShiftKeys.Any(IsDown));

    private static bool IsDown(VirtualKey key) =>
        Plugin.KeyState.IsVirtualKeyValid(key) && Plugin.KeyState[key];

    // ---- Capture mode -----------------------------------------------------------------------
    public void BeginCapture(HotkeyTarget target)
    {
        Capturing = target;
        capCtrl = capAlt = capShift = capSawModifier = false;

        // Anything already held when you click "Change" (including the mouse button you just
        // clicked with) must be ignored until released, or we'd record it by accident.
        ignoreUntilReleased.Clear();
        foreach (var key in Plugin.KeyState.GetValidVirtualKeys())
            if (IsDown(key)) ignoreUntilReleased.Add(key);
    }

    public void CancelCapture() => Capturing = HotkeyTarget.None;

    private void CaptureTick()
    {
        // Esc cancels (which also means Esc itself can't be used as a hotkey).
        if (IsDown(VirtualKey.ESCAPE) && !ignoreUntilReleased.Contains(VirtualKey.ESCAPE))
        {
            Capturing = HotkeyTarget.None;
            return;
        }

        ignoreUntilReleased.RemoveWhere(k => !IsDown(k));

        var (ctrl, alt, shift) = Mods();

        // A normal key pressed: that's the binding, with whatever modifiers are held right now.
        // This is how combos work: hold Ctrl+Alt, tap K -> "Ctrl+Alt+K".
        foreach (var key in Plugin.KeyState.GetValidVirtualKeys())
        {
            if (!IsDown(key) || ignoreUntilReleased.Contains(key) || IsReserved(key)) continue;
            Finish(new KeyBinding { Key = (int)key, Ctrl = ctrl, Alt = alt, Shift = shift });
            return;
        }

        // No normal key yet. Remember which modifiers were held. If they all let go without a
        // normal key ever being pressed, the binding is the modifier(s) alone ("hold Shift").
        if (ctrl || alt || shift)
        {
            capCtrl |= ctrl; capAlt |= alt; capShift |= shift;
            capSawModifier = true;
        }
        else if (capSawModifier)
        {
            Finish(new KeyBinding { Key = 0, Ctrl = capCtrl, Alt = capAlt, Shift = capShift });
        }
    }

    private void Finish(KeyBinding binding)
    {
        if (Capturing == HotkeyTarget.Lookup) S.LookupKey = binding;
        else if (Capturing == HotkeyTarget.Fee) S.FeeKey = binding;
        Capturing = HotkeyTarget.None;
        config.Save();
    }

    // Keys that can't be the "main" key: the modifiers themselves, Esc (cancel), and the mouse
    // buttons (codes 1 to 6), which would otherwise capture the click on the Change button.
    private static bool IsReserved(VirtualKey key) =>
        (int)key <= 6 || key == VirtualKey.ESCAPE
        || CtrlKeys.Contains(key) || AltKeys.Contains(key) || ShiftKeys.Contains(key);
}
