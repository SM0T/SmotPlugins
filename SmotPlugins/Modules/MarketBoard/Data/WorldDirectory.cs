// =====================================================================================
// Modules/MarketBoard/Data/WorldDirectory.cs  -  THE REGION / DATA CENTER / WORLD LISTS
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Loads the lists from Universalis once, caches them in the config, and serves them to the
// settings dropdowns. It only fetches when the settings window is actually open and the cache
// is missing or older than 30 days, so a normal session makes ZERO extra requests.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class WorldDirectory : IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly Configuration config;
    private readonly UniversalisClient client;
    private readonly CancellationTokenSource cts = new();

    // The background task parks its result here; the UI thread picks it up in Tick().
    // IDEA: only the UI thread touches the config. Background code hands results over through
    // one volatile field, so we never save the config from two threads at once.
    private volatile List<DataCenterEntry>? pending;
    private volatile bool loading;
    private volatile string? error;
    private bool attempted;   // UI thread only

    public bool Loading => loading;
    public string? Error => error;

    private MarketBoardSettings S => config.MarketBoard;

    public WorldDirectory(Configuration config, UniversalisClient client)
    {
        this.config = config;
        this.client = client;
    }

    // Called every frame by the settings window while it's open.
    public void Tick()
    {
        var p = pending;
        if (p != null)
        {
            pending = null;
            S.Directory = p;
            S.DirectoryFetchedAt = DateTimeOffset.UtcNow;
            config.Save();
        }

        var stale = S.Directory.Count == 0 || DateTimeOffset.UtcNow - S.DirectoryFetchedAt > MaxAge;

        // IDEA: AVOID RETRY STORMS. Tick runs 60x a second. If the fetch fails and we retried
        // whenever "stale" is still true, we'd hammer the server every frame. So we auto-try
        // exactly once per session; after a failure only the user's Reload button tries again.
        if (!attempted && !loading && stale) Reload();
    }

    public void Reload()
    {
        attempted = true;
        loading = true;
        error = null;

        _ = Task.Run(async () =>
        {
            try { pending = await client.FetchDirectoryAsync(cts.Token); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }   // only OUR cancel is silent; a timeout is an error
            catch (Exception ex)
            {
                error = FriendlyError.Describe(ex);
                Plugin.Log.Error(ex, "World list fetch failed");
            }
            finally { loading = false; }
        });
    }

    // ---- Lookups for the dropdowns (tiny lists, so plain LINQ each frame is fine) -----------
    public List<string> Regions() =>
        S.Directory.Select(d => d.Region).Where(r => r.Length > 0).Distinct().OrderBy(r => r).ToList();

    public List<string> DataCentersIn(string region) =>
        S.Directory.Where(d => d.Region == region).Select(d => d.Name).OrderBy(n => n).ToList();

    public List<string> WorldsIn(string dataCenter) =>
        S.Directory.FirstOrDefault(d => d.Name == dataCenter)?.Worlds ?? new List<string>();

    public void Dispose() => cts.Cancel();
}
