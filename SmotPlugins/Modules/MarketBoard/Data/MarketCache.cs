// =====================================================================================
// Modules/MarketBoard/Data/MarketCache.cs  -  WHAT WE REMEMBER BETWEEN REFRESHES
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace SmotPlugins.Modules.MarketBoard;

// Results are cached PER ITEM and tagged with the SCOPE they came from.
// IDEA: CACHE KEY DESIGN. Ask "what would make this stored answer wrong?" Here: a different
// item or a different scope. Anything else (switching groups, adding an item) can't make it
// wrong, so it must NOT throw the data away.
internal sealed record ItemData(MarketSnapshot Snapshot, PriceSummary Summary, DateTimeOffset FetchedAt);
internal sealed record MarketCache(string Scope, IReadOnlyDictionary<uint, ItemData> Items);
