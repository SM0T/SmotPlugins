// =====================================================================================
// Modules/MarketBoard/ChatItemListener.cs  -  "LINK ITEMS IN CHAT TO ADD THEM"
// When you link an item in FFXIV chat (right-click an item > Link), the chat message carries a
// special ItemPayload with the item's id. Dalamud lets plugins see every chat message, so while
// "listening" we pull those payloads out and add the items to a group.
//
// SAFETY, the important bit: we only react to the ECHO channel. Echo is the private channel only
// YOU can see (type /e in the chat box, then link items and press Enter). If we reacted to every
// channel, a stranger linking an item in Say/Party/Shout would be editing your groups. Also: if
// you forget to switch to Echo, your linked items go out as a normal chat message to other
// players, so start with /e.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace SmotPlugins.Modules.MarketBoard;

internal sealed class ChatItemListener : IDisposable
{
    // IDEA: AUTO-EXPIRE anything that listens to the outside world. A forgotten "listening" mode
    // is a surprise waiting to happen, so it turns itself off after 10 idle minutes. We check
    // lazily (only when a message arrives), so we don't need a timer at all.
    // Every chat line this plugin prints starts with this. IDEA: GUARD AGAINST HEARING YOURSELF.
    // Our own "Copied <item link>" line contains a real item link in the Echo channel, which is
    // exactly what this listener is waiting for. Without the check below, copying an item while
    // listening would add that item to the group. (A feedback loop: output becoming input.)
    public const string OwnPrefix = "[Smot's Plugins]";

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    private readonly GroupManager groups;
    private readonly ItemCatalog catalog;
    private readonly Action<string> say;       // how to print a line in chat (supplied by the module)

    private ItemGroup? target;                 // the group we're filling; null = not listening
    private DateTimeOffset lastActivity;

    public bool IsListening => target != null;
    public string? TargetName => target?.Name;

    public ChatItemListener(GroupManager groups, ItemCatalog catalog, Action<string> say)
    {
        this.groups = groups;
        this.catalog = catalog;
        this.say = say;
    }

    public void Start(ItemGroup group)
    {
        // IDEA: subscribe only WHILE needed. Every subscriber is code the game calls for every
        // chat line, so when we're not listening, we're not in that path at all.
        if (target == null) Plugin.ChatGui.ChatMessageUnhandled += OnChat;
        target = group;
        lastActivity = DateTimeOffset.UtcNow;
    }

    public void Stop()
    {
        if (target == null) return;
        Plugin.ChatGui.ChatMessageUnhandled -= OnChat;
        target = null;
    }

    public void Dispose() => Stop();

    // Game events arrive on the game's main thread, the same one that draws our windows, so
    // changing the group here can't collide with the UI mid-draw (unlike our network tasks).
    //
    // CHANGED for Dalamud API 15: the event now hands over ONE object (IChatMessage) instead of
    // separate type/sender/message parameters. IDEA: bundling parameters into one object lets an
    // API add new fields later without breaking every subscriber's method signature.
    private void OnChat(IChatMessage chat)
    {
        if (chat.LogKind != XivChatType.Echo || target == null) return;
        if (chat.Message.TextValue.StartsWith(OwnPrefix, StringComparison.Ordinal)) return;   // our own line

        if (DateTimeOffset.UtcNow - lastActivity > IdleTimeout)
        {
            Stop();
            say("Stopped listening (10 minutes with nothing linked).");
            return;
        }

        // The group could have been deleted while we were listening.
        if (groups.IndexOf(target) < 0)
        {
            Stop();
            say("Stopped listening: that group was deleted.");
            return;
        }

        var ids = chat.Message.Payloads.OfType<ItemPayload>().Select(p => Normalize(p.ItemId)).Distinct().ToList();
        if (ids.Count == 0) return;     // an Echo line with no item link: ignore it
        lastActivity = DateTimeOffset.UtcNow;

        var added = new List<string>();
        var already = new List<string>();
        var notSellable = 0;

        foreach (var id in ids)
        {
            if (!catalog.Contains(id)) { notSellable++; continue; }
            if (groups.AddItems(target, new[] { id }) == 1) added.Add(catalog.NameOf(id));
            else already.Add(catalog.NameOf(id));
        }

        var parts = new List<string>();
        if (added.Count > 0) parts.Add($"Added {string.Join(", ", added)}");
        if (already.Count > 0) parts.Add($"already in group: {string.Join(", ", already)}");
        if (notSellable > 0) parts.Add($"{notSellable} can't be sold on the market board");
        say($"{string.Join("; ", parts)} -> \"{target.Name}\" ({target.ItemIds.Count} items).");
    }

    // Item ids in chat can carry a flag: +1,000,000 means high quality, +500,000 means
    // collectable. Strip it so "Iron Ore HQ" and "Iron Ore" are the same market item.
    private static uint Normalize(uint raw) =>
        raw >= 1_000_000 ? raw - 1_000_000 : raw >= 500_000 ? raw - 500_000 : raw;
}
