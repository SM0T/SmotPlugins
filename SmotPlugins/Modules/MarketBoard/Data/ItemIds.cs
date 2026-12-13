// =====================================================================================
// Modules/MarketBoard/Data/ItemIds.cs  -  ONE PLACE FOR "CLEAN UP A GAME ITEM ID"
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// Item ids that come from the game's UI or chat can carry a flag added on top of the real id:
//   +1,000,000 = high quality      +500,000 = collectable
// "Iron Ore" and "Iron Ore HQ" are the same market item, so we strip the flag.
// =====================================================================================

namespace SmotPlugins.Modules.MarketBoard;

internal static class ItemIds
{
    public static uint Normalize(ulong raw) =>
        (uint)(raw >= 1_000_000 ? raw - 1_000_000 : raw >= 500_000 ? raw - 500_000 : raw);
}
