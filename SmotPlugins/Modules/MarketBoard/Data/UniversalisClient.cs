// =====================================================================================
// Modules/MarketBoard/Data/UniversalisClient.cs  -  TALKING TO THE OUTSIDE WORLD
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Dalamud gives plugins NO direct access to market board data. The community-standard
// answer is Universalis (universalis.app): players' clients upload what they see on the
// board, and Universalis serves it back over a public web API. So the plugin is really a
// small HTTP client + a nice UI. This file is a good template for any "call a REST API" code.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SmotPlugins.Modules.MarketBoard;

public sealed class UniversalisClient : IDisposable
{
    // IDEA: ONE long-lived HttpClient, reused for every request. Creating a new one per call
    // leaks sockets (a classic production bug). In ASP.NET you'd get this from IHttpClientFactory.
    // How many recent sales to ask for per item. It rides along in the SAME request as the listings,
    // so history costs no extra calls, only a slightly bigger response.
    private const int HistoryEntries = 20;

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public UniversalisClient()
    {
        // Be a good API citizen: identify yourself so the maintainers can contact you or
        // rate-limit you specifically instead of blocking everyone.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SmotPlugins/0.1 (FFXIV Dalamud plugin)");
    }

    // Returns itemId -> snapshot. Items Universalis has no data for are simply absent.
    public async Task<Dictionary<uint, MarketSnapshot>> FetchAsync(
        string scope, IReadOnlyList<uint> itemIds, CancellationToken ct)
    {
        var result = new Dictionary<uint, MarketSnapshot>();

        // IDEA: BATCHING. One request for 100 items beats 100 requests for 1 item: fewer round
        // trips, less rate-limit pressure, kinder to the server. The API caps a request at 100 ids.
        foreach (var chunk in itemIds.Distinct().Chunk(100))
        {
            var url = $"https://universalis.app/api/v2/{Uri.EscapeDataString(scope)}/{string.Join(',', chunk)}" +
                      $"?listings=40&entries={HistoryEntries}";     // 40 cheapest listings + the most recent sales (same request, no extra cost)

            // `await` frees the thread while the network works. The game never freezes on our request.
            using var response = await http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();     // throws on 4xx/5xx; the caller shows the message

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            // QUIRK: the API's response SHAPE depends on how many ids you asked for.
            //   many ids -> { "items": { "5333": {...}, "5334": {...} } }
            //   one id   -> { "itemID": 5333, ... }   (the item itself, no wrapper)
            // Real-world APIs have quirks like this all the time. Handle both and never assume.
            if (root.TryGetProperty("items", out var items))
            {
                foreach (var prop in items.EnumerateObject())
                {
                    var snap = ParseItem(prop.Value, uint.Parse(prop.Name));
                    result[snap.ItemId] = snap;
                }
            }
            else
            {
                var snap = ParseItem(root, chunk[0]);
                result[snap.ItemId] = snap;
            }
        }

        return result;
    }

    // ---- Region / data center / world lists -------------------------------------------
    // Two tiny requests: /data-centers gives [{name, region, worlds:[ids]}] and /worlds gives
    // [{id, name}]. We join them so each data center carries its world NAMES.
    // IDEA: asking the API what it supports beats hardcoding lists that go stale when the
    // game adds a world or data center.
    public async Task<List<DataCenterEntry>> FetchDirectoryAsync(CancellationToken ct)
    {
        var worldNames = new Dictionary<int, string>();
        using (var resp = await http.GetAsync("https://universalis.app/api/v2/worlds", ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            foreach (var w in doc.RootElement.EnumerateArray())
                worldNames[w.GetProperty("id").GetInt32()] = w.GetProperty("name").GetString() ?? "";
        }

        var result = new List<DataCenterEntry>();
        using (var resp = await http.GetAsync("https://universalis.app/api/v2/data-centers", ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            foreach (var dc in doc.RootElement.EnumerateArray())
            {
                var worlds = new List<string>();
                if (dc.TryGetProperty("worlds", out var ids))
                    foreach (var id in ids.EnumerateArray())
                        if (worldNames.TryGetValue(id.GetInt32(), out var name) && name.Length > 0)
                            worlds.Add(name);
                worlds.Sort(StringComparer.OrdinalIgnoreCase);

                result.Add(new DataCenterEntry
                {
                    Name = dc.GetProperty("name").GetString() ?? "",
                    Region = dc.TryGetProperty("region", out var r) ? r.GetString() ?? "" : "",
                    Worlds = worlds,
                });
            }
        }
        return result;
    }

    // IDEA: DEFENSIVE PARSING. We never trust that a field exists. TryGetProperty + a default
    // means a renamed/missing field degrades one value instead of crashing the whole refresh.
    // (Never trust data from outside your own process: the #1 rule of backend work.)
    private static MarketSnapshot ParseItem(JsonElement e, uint fallbackId)
    {
        var id = e.TryGetProperty("itemID", out var idEl) ? idEl.GetUInt32() : fallbackId;
        var lastUpload = e.TryGetProperty("lastUploadTime", out var lu) ? lu.GetInt64() : 0;   // milliseconds since 1970

        var listings = new List<Listing>();
        if (e.TryGetProperty("listings", out var arr))
        {
            foreach (var l in arr.EnumerateArray())
            {
                listings.Add(new Listing(
                    PricePerUnit: l.GetProperty("pricePerUnit").GetInt64(),
                    Quantity: l.GetProperty("quantity").GetInt32(),
                    IsHq: l.TryGetProperty("hq", out var hq) && hq.GetBoolean(),
                    World: l.TryGetProperty("worldName", out var w) ? w.GetString() ?? "" : "",
                    // QUIRK: this timestamp is in SECONDS while lastUploadTime above is MILLISECONDS.
                    LastReview: DateTimeOffset.FromUnixTimeSeconds(
                        l.TryGetProperty("lastReviewTime", out var r) ? r.GetInt64() : 0),
                    // The buyer fee for this stack (the API calls it the Gil sales tax), or -1 if absent.
                    Tax: l.TryGetProperty("tax", out var tax) && tax.ValueKind == JsonValueKind.Number ? tax.GetInt64() : -1));
            }
        }

        // Recent sales: same defensive style as above. (Note we never read buyerName.)
        var sales = new List<Sale>();
        if (e.TryGetProperty("recentHistory", out var history) && history.ValueKind == JsonValueKind.Array)
        {
            foreach (var h in history.EnumerateArray())
            {
                sales.Add(new Sale(
                    PricePerUnit: h.GetProperty("pricePerUnit").GetInt64(),
                    Quantity: h.TryGetProperty("quantity", out var q) ? q.GetInt32() : 1,
                    IsHq: h.TryGetProperty("hq", out var hq) && hq.GetBoolean(),
                    World: h.TryGetProperty("worldName", out var w) ? w.GetString() ?? "" : "",
                    Time: DateTimeOffset.FromUnixTimeSeconds(h.TryGetProperty("timestamp", out var t) ? t.GetInt64() : 0)));
            }
        }

        // Average units sold per day, as calculated by Universalis. Can be missing or null.
        var perDay = e.TryGetProperty("regularSaleVelocity", out var vel) && vel.ValueKind == JsonValueKind.Number
            ? vel.GetDouble() : 0;

        return new MarketSnapshot(id, listings, DateTimeOffset.FromUnixTimeMilliseconds(lastUpload), sales, perDay);
    }

    public void Dispose() => http.Dispose();
}
