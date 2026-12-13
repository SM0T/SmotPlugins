// =====================================================================================
// Modules/Timers/UI/ITimerWindows.cs  -  THE MODULE'S VIEW OF "ALL THE WINDOWS"
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// IDEA: DEPEND ON A SMALL INTERFACE, NOT ON THE CONCRETE THING. TimerModule only needs to say
// "open the list", "sync the windows to the data", "flash this one". It doesn't care how the
// windows are built. This file also holds NoTimerWindows, a do-nothing version the module uses
// whenever it is switched off, so it never has to check for null (the "null object" pattern).
// =====================================================================================

namespace SmotPlugins.Modules.Timers;

internal interface ITimerWindows : System.IDisposable
{
    void OpenMain();
    void ToggleMain();
    void ToggleSettings();

    // Make the open windows match the data: create windows for timers that have WindowOpen set,
    // close/remove windows whose timer was deleted or dismissed.
    void Sync();

    // Highlight a timer's window briefly (the "Flash" alert).
    void Flash(TimerData timer);
}

// Used while the module is disabled. Every method does nothing.
internal sealed class NoTimerWindows : ITimerWindows
{
    public void OpenMain() { }
    public void ToggleMain() { }
    public void ToggleSettings() { }
    public void Sync() { }
    public void Flash(TimerData timer) { }
    public void Dispose() { }
}
