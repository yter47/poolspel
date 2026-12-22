using System.Globalization;
using System.Text.Json.Nodes;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Läser rätta tecken och vinstbelopp ur Svenska Spels JSON.
///
/// Två källor:
/// - Det officiella resultatet (draws/{nr}/result) finns först när omgången är avgjord och har
///   både tecken och utdelning.
/// - Omgången (draws/{nr}) har ställningen match för match, även under pågående matcher. Därför
///   räknas bara matcher som är slut; övriga blir "?" (<see cref="Missing"/>).
/// </summary>
public static class OutcomeParser
{
    public const string Missing = "?";
    private static readonly CultureInfo SwedishCulture = new("sv-SE");

    /// <summary>Tecken i matchordning ur det officiella resultatet.</summary>
    public static List<string> SignsFromResult(JsonNode result) =>
        InOrder(result["events"])
            .Select(e => Sign(Text(e?["outcome"])) ?? Missing)
            .ToList();

    /// <summary>Tecken i matchordning ur omgången. Matcher som inte är slut blir "?".</summary>
    public static List<string> SignsFromDraw(JsonNode draw) =>
        InOrder(draw["drawEvents"])
            .Select(e => SignFromDrawEvent(e) ?? Missing)
            .ToList();

    /// <summary>
    /// Behåller tidigare sparade tecken (t.ex. manuellt satta) för matcher där källan saknar resultat.
    /// Källans tecken vinner alltid när det finns.
    /// </summary>
    public static List<string> KeepKnownSigns(IReadOnlyList<string> fetched, IReadOnlyList<string> saved) =>
        fetched
            .Select((s, i) => s == Missing && fetched.Count == saved.Count ? saved[i] : s)
            .ToList();

    /// <summary>Utdelning per vinstgrupp ur det officiella resultatet.</summary>
    public static List<PrizeDivisionDto> Prizes(JsonNode result) =>
        (result["distribution"] as JsonArray ?? [])
            .Where(d => d is not null)
            .Select(d => new PrizeDivisionDto(
                Text(d!["name"]) ?? "",
                int.TryParse(Text(d["winners"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ? w : 0,
                decimal.TryParse(Text(d["amount"]), NumberStyles.Number, SwedishCulture, out var a) ? a : 0m))
            .ToList();

    private static string? SignFromDrawEvent(JsonNode? ev)
    {
        if (ev?["match"] is not { } match || !IsFinished(match)) return null;

        // Bara ordinarie tid räknas; "Current" kan vara en pågående match eller innehålla förlängning
        var fulltime = (match["result"] as JsonArray)?.FirstOrDefault(r =>
            string.Equals(Text(r?["sportEventResultType"]), "Fulltime", StringComparison.OrdinalIgnoreCase));
        if (!int.TryParse(Text(fulltime?["home"]), out var home) ||
            !int.TryParse(Text(fulltime?["away"]), out var away)) return null;
        return home > away ? "1" : home == away ? "X" : "2";
    }

    /// <summary>"Slut", "Slut efter straffläggning" m.fl.</summary>
    private static bool IsFinished(JsonNode match) =>
        Text(match["status"])?.StartsWith("Slut", StringComparison.OrdinalIgnoreCase) == true;

    private static IEnumerable<JsonNode?> InOrder(JsonNode? events) =>
        (events as JsonArray ?? [])
            .OrderBy(e => int.TryParse(Text(e?["eventNumber"]), out var n) ? n : 0);

    private static string? Sign(string? s) =>
        s?.Trim().ToUpperInvariant() is "1" or "X" or "2" ? s.Trim().ToUpperInvariant() : null;

    /// <summary>Värdet som text, oavsett om källan skickar tal eller sträng.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue v ? v.ToString() : null;
}
