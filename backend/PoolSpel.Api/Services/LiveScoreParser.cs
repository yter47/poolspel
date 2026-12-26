using System.Globalization;
using System.Text.Json.Nodes;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Läser ställningen match för match ur Svenska Spels omgång (draws/{nr}).
///
/// Så här ser fältet "result" ut: tomt före avspark, "Current" när matchen pågår och dessutom
/// "Fulltime" när den är slut. Efter slutsignal räknas bara ordinarie tid.
/// </summary>
public static class LiveScoreParser
{
    public const string Waiting = "waiting";
    public const string Live = "live";
    public const string Finished = "finished";

    public static List<LiveScore> Parse(JsonNode draw) =>
        (draw["drawEvents"] as JsonArray ?? []).Select(ParseEvent).OfType<LiveScore>().OrderBy(m => m.EventNumber).ToList();

    private static LiveScore? ParseEvent(JsonNode? ev)
    {
        if (!int.TryParse(Text(ev?["eventNumber"]), out var number)) return null;
        var match = ev!["match"];
        var status = Text(match?["status"])?.Trim();
        DateTime? start = DateTimeOffset.TryParse(Text(match?["matchStart"]), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at.UtcDateTime : null;

        if (Text(ev["cancelled"]) == "true") return new(number, start, Waiting, "Inställd", null, null);

        bool finished = OutcomeParser.IsFinished(match);
        // En match som är slut men saknar slutresultat får inget tecken, hellre än fel tecken
        var score = Score(match, finished ? "Fulltime" : "Current");
        bool started = finished || (score is not null &&
            !string.Equals(Text(match?["sportEventStatus"]), "NotStarted", StringComparison.OrdinalIgnoreCase));
        return started
            ? new(number, start, finished ? Finished : Live, status, score?.Home, score?.Away)
            : new(number, start, Waiting, status, null, null);
    }

    private static (int Home, int Away)? Score(JsonNode? match, string type)
    {
        var result = (match?["result"] as JsonArray)?.FirstOrDefault(r =>
            string.Equals(Text(r?["sportEventResultType"]), type, StringComparison.OrdinalIgnoreCase));
        return int.TryParse(Text(result?["home"]), out var h) && int.TryParse(Text(result?["away"]), out var a) ? (h, a) : null;
    }

    private static string? Text(JsonNode? node) => node is JsonValue v ? v.ToString() : null;
}
