using System.Globalization;
using System.Text.Json.Nodes;

namespace PoolSpel.Api.Services;

/// <summary>
/// Bestämmer när en omgång ska sparas och om ett svar säkert är från före spelstopp.
///
/// En omgång sparas första gången den syns och sedan en gång per steg i <see cref="Stages"/>.
/// Har datorn sovit förbi ett eller flera steg tas en enda bild när den vaknar. Hur långt före
/// spelstopp bilden verkligen togs sparas alltid, så ett steg är bara ett mål.
/// </summary>
public static class SnapshotPlanner
{
    /// <summary>Tid före spelstopp, längst bort först.</summary>
    public static readonly IReadOnlyList<TimeSpan> Stages =
        [TimeSpan.FromHours(24), TimeSpan.FromHours(3), TimeSpan.FromMinutes(45), TimeSpan.FromMinutes(10)];

    /// <summary>Så ofta letas nya omgångar och flyttade spelstopp när inget steg är närmare.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    /// <summary>Mellan omgångar, när inget är öppet.</summary>
    public static readonly TimeSpan IdleInterval = TimeSpan.FromHours(12);

    /// <summary>Första steget efter en tidpunkt, eller null om inget återstår.</summary>
    public static DateTime? NextStage(DateTime closeTime, DateTime after) =>
        Stages.Select(s => (DateTime?)(closeTime - s)).FirstOrDefault(t => t > after);

    public static bool IsDue(DateTime closeTime, DateTime? latestSnapshot, DateTime now) =>
        now < closeTime && (latestSnapshot is not { } latest || NextStage(closeTime, latest) <= now);

    /// <summary>Nästa anrop efter en lyckad hämtning som visade de här öppna omgångarna.</summary>
    public static DateTime NextCheck(IEnumerable<DateTime> openCloseTimes, DateTime checkedAt)
    {
        var closes = openCloseTimes.ToList();
        if (closes.Count == 0) return checkedAt + IdleInterval;
        return closes
            .Select(c => NextStage(c, checkedAt))
            .OfType<DateTime>()
            .Append(checkedAt + CheckInterval)
            .Min();
    }

    /// <summary>
    /// Omgångar som borde vara öppna men saknas i svaret. Ett tomt eller konstigt svar får inte
    /// tolkas som att omgången är slut, för då går resten av bilderna före spelstopp förlorade.
    /// </summary>
    public static List<OpenDraw> Missing(IEnumerable<OpenDraw> known, IReadOnlyCollection<OpenDraw> open, DateTime now) =>
        known.Where(k => k.CloseTime > now && open.All(o => o.DrawNumber != k.DrawNumber)).ToList();

    /// <summary>Första anropet efter start, så att en omstart inte ger onödiga anrop.</summary>
    public static DateTime FirstCheck(IEnumerable<KnownRound> openRounds, DateTime now) =>
        openRounds
            .Select(r => NextCheck([r.Draw.CloseTime], r.LatestSnapshot))
            .DefaultIfEmpty(now)
            .Min();

    /// <summary>
    /// Läser omgångens nummer och spelstopp om svaret säkert är från före spelstopp, annars null.
    /// Datorns klocka räcker inte som bevis, så omgången måste vara öppen enligt Svenska Spel och
    /// fördelningen får inte vara daterad efter spelstopp.
    /// </summary>
    public static OpenDraw? ReadOpenDraw(JsonNode? draw, DateTime fetchedAt)
    {
        if (draw is not JsonObject) return null;
        if (Text(draw["drawNumber"]) is not { Length: > 0 } number) return null;
        if (Time(draw["regCloseTime"]) is not { } closeTime || fetchedAt >= closeTime) return null;
        if (!string.Equals(Text(draw["drawState"]), "Open", StringComparison.OrdinalIgnoreCase)) return null;
        if (draw["drawEvents"] is not JsonArray { Count: > 0 } events) return null;

        var datedAfterClose = events.Any(e =>
            e is JsonObject && e["svenskaFolket"] is JsonObject people && Time(people["date"]) >= closeTime);
        return datedAfterClose ? null : new OpenDraw(number, closeTime);
    }

    private static string? Text(JsonNode? node) => node is JsonValue v ? v.ToString() : null;

    private static DateTime? Time(JsonNode? node) =>
        DateTimeOffset.TryParse(Text(node), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.UtcDateTime
            : null;
}

/// <summary>En öppen omgång som redan har minst en bild sparad.</summary>
public record KnownRound(OpenDraw Draw, DateTime LatestSnapshot);

public record OpenDraw(string DrawNumber, DateTime CloseTime);
