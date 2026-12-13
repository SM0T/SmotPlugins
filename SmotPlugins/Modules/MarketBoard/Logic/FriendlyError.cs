// =====================================================================================
// Modules/MarketBoard/Logic/FriendlyError.cs  -  TURN AN EXCEPTION INTO A SENTENCE A PLAYER CAN USE
// Co-written with Claude Sonnet 5.5 (Anthropic), December 2026.
//
// An exception's own message is written for programmers ("Response status code does not
// indicate success: 429"). This turns the common failures into plain advice. The full technical
// details are still written to the Dalamud log (/xllog) by whoever catches the error.
//
// IDEA: TWO AUDIENCES, TWO MESSAGES. Users get what happened and what to do next; developers get
// the stack trace. Web APIs do the same: a friendly "please try again" page for the visitor and a
// detailed entry in the server log for you.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;

namespace SmotPlugins.Modules.MarketBoard;

internal static class FriendlyError
{
    public static string Describe(Exception ex) => ex switch
    {
        // By the time an error reaches us, a cancellation we caused ourselves (closing the window)
        // was already filtered out, so this is the HttpClient timeout.
        OperationCanceledException =>
            "Universalis didn't answer in time. Try Refresh again.",

        // The server answered with an error code (this is what EnsureSuccessStatusCode throws).
        HttpRequestException { StatusCode: { } code } =>
            DescribeStatus((int)code),

        // No status code at all means the request never got an answer: DNS, firewall, server down...
        HttpRequestException =>
            "Couldn't reach Universalis. It may be down, or something (a firewall, VPN or antivirus) may be blocking the connection.",

        // We got an answer, but it wasn't shaped the way our parsing expects.
        JsonException or KeyNotFoundException or InvalidOperationException or FormatException =>
            "Universalis sent data in a format this plugin didn't expect. Details are in /xllog.",

        _ => $"{ex.Message} (details in /xllog)",
    };

    private static string DescribeStatus(int code) => code switch
    {
        429 => "Universalis asked us to slow down (too many requests). Wait a minute and try again.",
        404 => "Universalis couldn't find that place. Check the region, data center and world in Settings.",
        400 => "Universalis rejected the request (error 400). Details are in /xllog.",
        >= 500 => $"Universalis is having problems right now (error {code}). Try again in a little while.",
        >= 400 => $"Universalis refused the request (error {code}).",
        _ => $"Unexpected answer from Universalis (status {code}).",
    };
}
