// =====================================================================================
// Modules/Timers/Logic/HeartbeatFile.cs  -  "LAST SEEN ALIVE", FOR CRASH-SAFE LOG-OFF
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// THE PROBLEM: "Pause while I'm away" needs to know when you left. But a crash, a force-close
// or a Task Manager kill never sends a "log-off" event, so we can't rely on one.
//
// THE FIX (IDEA: HEARTBEAT): while the game runs, write a tiny file every few seconds saying
// "I was alive at this moment, as this character". Next launch, if the file shows a PREVIOUS
// game session, we know exactly when the old session ended, and can apply the log-off rules
// retroactively, as if the game had said goodbye at that moment.
//
// It is a separate tiny file on purpose. Config.Save() rewrites the WHOLE config (including
// your market board groups); doing that every few seconds would be wasteful and risky.
// =====================================================================================

using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SmotPlugins.Modules.Timers;

public sealed class HeartbeatSnapshot
{
    public long LastAliveUtcTicks { get; set; }
    public long ProcessStartUtcTicks { get; set; }   // identifies WHICH game session wrote this
    public ulong CharacterId { get; set; }           // who was logged in (0 = nobody)
    public bool LoggedIn { get; set; }
}

public sealed class HeartbeatFile
{
    private readonly string path;

    // `directory` is the plugin's config folder; the module passes it in.
    public HeartbeatFile(string directory) => path = Path.Combine(directory, "timer-heartbeat.json");

    public static long CurrentProcessStartUtcTicks() =>
        Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;

    // IDEA: TELLING "PLUGIN RELOADED" FROM "GAME RESTARTED". If the saved process start time
    // matches this process, the game never closed (the plugin was just reloaded), so no
    // log-off rules should fire. A 2 second tolerance absorbs timestamp rounding.
    public static bool IsSameSession(HeartbeatSnapshot snapshot) =>
        Math.Abs(snapshot.ProcessStartUtcTicks - CurrentProcessStartUtcTicks()) < 2 * TimeSpan.TicksPerSecond;

    public HeartbeatSnapshot? Read()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<HeartbeatSnapshot>(File.ReadAllText(path)) : null;
        }
        catch
        {
            return null;   // a damaged heartbeat just means "no info", never a crash
        }
    }

    // IDEA: ATOMIC WRITE. Write a temp file, then swap it into place in one step, so a crash
    // in the middle of writing can never leave a half-written heartbeat behind.
    public bool Write(HeartbeatSnapshot snapshot)
    {
        try
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch
        {
            return false;  // disk hiccup: skip this beat, try again next time
        }
    }
}
