// =====================================================================================
// Modules/MarketBoard/UI/MarketBoardWindow.Refresh.cs  -  REFRESH: FETCHING PRICES IN THE BACKGROUND
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Part of the MarketBoardWindow class (see MarketBoardWindow.cs).
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed partial class MarketBoardWindow
{
    // =================================================================================
    // REFRESH  (kicks off background work; never blocks the UI)
    // =================================================================================
    // What the Refresh button fetches: the selected group, plus the quick-look item if it isn't in it.
    private List<uint> RefreshTargets(ItemGroup? group)
    {
        var ids = group != null ? new List<uint>(group.ItemIds) : new List<uint>();
        if (quickLookId is { } q && !ids.Contains(q)) ids.Add(q);
        return ids;
    }

    private void Refresh(IReadOnlyCollection<uint> ids, string scope)
    {
        if (loading) { statusMessage = "Still loading the last request..."; return; }

        var now = DateTimeOffset.UtcNow;
        var baseCache = cache is { } c && c.Scope == scope ? c : null;
        var cooldown = Settings.RefreshCooldownSeconds;     // now a setting

        // Only ask Universalis about items we have no data for, or whose data is older than the
        // cooldown. IDEA: DON'T REFETCH WHAT YOU ALREADY HAVE.
        var toFetch = ids.Distinct().Where(id =>
            baseCache == null
            || !baseCache.Items.TryGetValue(id, out var d)
            || (now - d.FetchedAt).TotalSeconds >= cooldown).ToList();

        if (toFetch.Count == 0)
        {
            statusMessage = $"Already up to date (data is under {cooldown}s old).";
            return;
        }

        statusMessage = "";
        loading = true;
        error = null;
        var range = Settings.OutlierRange;

        _ = Task.Run(async () =>
        {
            try
            {
                var fetched = await client.FetchAsync(scope, toFetch, cts.Token);
                var stamp = DateTimeOffset.UtcNow;

                // MERGE into what we already had instead of replacing it.
                var merged = new Dictionary<uint, ItemData>(
                    baseCache?.Items ?? Enumerable.Empty<KeyValuePair<uint, ItemData>>());

                foreach (var id in toFetch)
                {
                    // Items Universalis returned nothing for still get an entry (zero listings),
                    // so they show "no listings" and aren't re-requested on every click.
                    var snap = fetched.TryGetValue(id, out var s)
                        ? s
                        : new MarketSnapshot(id, Array.Empty<Listing>(), DateTimeOffset.MinValue);
                    merged[id] = new ItemData(snap, MarketStats.Summarize(snap, stamp, range), stamp);
                }

                cache = new MarketCache(scope, merged);    // the atomic swap
            }
            // IDEA: a TIMEOUT also arrives as an OperationCanceledException. Only swallow it when WE
            // cancelled (window closed); a timeout must fall through to the error message below.
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { /* window closed mid-request: fine */ }
            catch (Exception ex)
            {
                error = FriendlyError.Describe(ex);                  // what the player sees
                Plugin.Log.Error(ex, "Market refresh failed");     // what the developer sees (/xllog)
            }
            finally { loading = false; }
        });
    }
}
