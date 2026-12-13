// =====================================================================================
// Modules/MarketBoard/Logic/MarketStats.cs  -  THE "DON'T BELIEVE THE 1 GIL LISTING" MATH
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Pure functions: data in, numbers out. No game, no network, no UI. IDEA: keep the "brain"
// of a feature free of side effects. It's trivially unit-testable (feed it fake listings,
// check the output) and you can reuse it anywhere (plugin, web API, a console tool).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;

namespace SmotPlugins.Modules.MarketBoard;

// IDEA: `record` = an immutable data holder with free equality/ToString. Immutable data is
// safe to hand between threads (network thread builds it, UI thread reads it).
// Tax is the buyer fee Universalis reports for the whole stack (-1 = the field was missing).
public sealed record Listing(long PricePerUnit, int Quantity, bool IsHq, string World, DateTimeOffset LastReview, long Tax = -1)
{
    // If the API ever stops sending the fee, estimate it rather than silently showing no fee.
    private const double EstimatedBuyerFeeRate = 0.05;

    // What one unit REALLY costs you: the stack's price plus the fee, divided by the quantity.
    // We use the exact fee from the API when we have it, because the game rounds per stack.
    public double CostPerUnit
    {
        get
        {
            if (Quantity <= 0) return PricePerUnit;
            var stack = PricePerUnit * (double)Quantity;
            var fee = Tax >= 0 ? Tax : stack * EstimatedBuyerFeeRate;
            return (stack + fee) / Quantity;
        }
    }
}

// One completed sale (from Universalis's recent history). The buyer's name is deliberately NOT
// kept: we don't need it, and not storing data you don't need is the safest privacy policy.
public sealed record Sale(long PricePerUnit, int Quantity, bool IsHq, string World, DateTimeOffset Time);

// IDEA: OPTIONAL RECORD PARAMETERS. Sales and SalesPerDay have defaults, so every place that
// already built a MarketSnapshot with three arguments still compiles unchanged. Adding a field
// without breaking existing callers is how APIs grow safely.
public sealed record MarketSnapshot(
    uint ItemId,
    IReadOnlyList<Listing> Listings,
    DateTimeOffset LastUpload,
    IReadOnlyList<Sale>? Sales = null,
    double SalesPerDay = 0);

public sealed record PriceSummary(
    int TotalListings,
    int TrustedListings,
    double Average,              // mean of the trusted listings
    Listing? Nearest,            // trusted listing closest to the average (ties -> cheaper)
    Listing? LowestTrusted,      // cheapest listing that survived filtering = the price you'd undercut
    IReadOnlyList<Listing> Outliers,
    int ConfidencePct,           // 0-100
    string ConfidenceLabel,
    double SizeScore, double FreshScore, double SpreadScore, double FloorScore, double CleanScore) // each 0-1
{
    public static readonly PriceSummary Empty =
        new(0, 0, 0, null, null, Array.Empty<Listing>(), 0, "No data", 0, 0, 0, 0, 0);
}

public static class MarketStats
{
    private const double OutlierTolerance = 2.5;   // robust-spread multiples (see STEP 1)
    private const double FreshnessHalfLifeHours = 48;
    private const double IdealSampleSize = 8;      // this many trusted listings = full size score

    // outlierRange: "ignore listings more than N times above/below the median" (from settings).
    public static PriceSummary Summarize(MarketSnapshot snap, DateTimeOffset now, double outlierRange)
    {
        var all = snap.Listings;
        if (all.Count == 0) return PriceSummary.Empty;

        // ---- STEP 1: find outliers ---------------------------------------------------
        // IDEA: use the MEDIAN, not the mean, to find "normal". One 9,999,999,999 gil listing
        // drags a mean to the moon, but the median barely moves (robustness).
        // IDEA: work in LOG space. Prices are multiplicative: "2.5x too cheap" matters equally
        // at 100 gil and 100,000 gil. log10 turns ratios into plain distances.
        var logs = all.Select(l => Math.Log10(Math.Max(1, l.PricePerUnit))).ToList();
        var median = Median(logs);

        // MAD = Median Absolute Deviation: the median of "how far is each point from the median".
        // x1.4826 rescales it to be comparable to a standard deviation for bell-shaped data.
        var mad = Median(logs.Select(x => Math.Abs(x - median)).ToList()) * 1.4826;

        // How far from the median still counts as a real price? A fixed tight band would throw
        // away a listing at 40 next to a median of 100, even though in a falling market 40 is a
        // real price you'd have to undercut. So the allowed distance is the LARGER of:
        //   (a) the user's range setting (4x by default), and
        //   (b) what the data's own spread suggests (a wildly spread market earns more slack).
        // 1 gil and 9,999,999,999 are still hundreds of times away, so they're still caught.
        var allowed = Math.Max(Math.Log10(Math.Max(1.5, outlierRange)), OutlierTolerance * mad);

        var trusted = new List<Listing>();
        var outliers = new List<Listing>();
        for (var i = 0; i < all.Count; i++)
            (Math.Abs(logs[i] - median) <= allowed ? trusted : outliers).Add(all[i]);

        if (trusted.Count == 0) { trusted.AddRange(all); outliers.Clear(); }   // safety net

        // ---- STEP 2: headline numbers ------------------------------------------------
        var avg = trusted.Average(l => (double)l.PricePerUnit);
        var nearest = trusted.OrderBy(l => Math.Abs(l.PricePerUnit - avg)).ThenBy(l => l.PricePerUnit).First();
        var lowest = trusted.MinBy(l => l.PricePerUnit)!;

        // ---- STEP 3: confidence ("how much should I believe this?") -------------------
        // Five independent signals, each squashed to 0..1, then blended by weight.
        // IDEA: a "score" is a weighted sum of normalized signals. Each answers one question.

        // (a) Sample size: more trusted listings = more evidence.
        var size = Math.Min(1.0, trusted.Count / IdealSampleSize);

        // (b) Freshness: exponential decay with a half-life (every 48h of staleness halves it).
        var ageHours = Math.Max(0, (now - snap.LastUpload).TotalHours);
        var fresh = Math.Pow(0.5, ageHours / FreshnessHalfLifeHours);

        // (c) Spread: coefficient of variation = stddev / mean among the trusted listings.
        var variance = trusted.Average(l => Math.Pow(l.PricePerUnit - avg, 2));
        var cv = avg > 0 ? Math.Sqrt(variance) / avg : 1;
        var spread = 1 - Math.Min(1.0, cv);

        // (d) NEW, price floor: how far below the average is the cheapest trusted listing?
        // A cheapest listing at 40 against an average of 78 means the market is sliding and the
        // average is stale. 1.0 = floor sits at the average, 0.5 = floor is half the average.
        var floor = avg > 0 ? Math.Min(1.0, lowest.PricePerUnit / avg) : 0;

        // (e) Cleanliness: fraction of listings we didn't have to throw away.
        var clean = (double)trusted.Count / all.Count;

        var score = 100 * (0.30 * size + 0.25 * fresh + 0.20 * spread + 0.15 * floor + 0.10 * clean);
        var pct = (int)Math.Round(Math.Clamp(score, 0, 100));
        var label = pct >= 75 ? "High" : pct >= 45 ? "Medium" : "Low";

        return new PriceSummary(all.Count, trusted.Count, avg, nearest, lowest, outliers,
            pct, label, size, fresh, spread, floor, clean);
    }

    // The typical recent sale price (median, so one 1-gil dump or 9,999,999 fluke can't skew it).
    // Null when there are no sales.
    public static double? MedianSalePrice(IReadOnlyList<Sale>? sales) =>
        sales is { Count: > 0 } ? Median(sales.Select(x => (double)x.PricePerUnit).ToList()) : null;

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();    // copy, so the caller's list isn't reordered
        var n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
    }
}
