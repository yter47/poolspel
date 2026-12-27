using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using Match = PoolSpel.Api.Models.Match;

namespace PoolSpel.Api.Services;

/// <summary>
/// Hämtar omgångsdata från Svenska Spels öppna API och mappar till egna modeller.
/// Svaren cachas i 5 minuter för att undvika onödig belastning.
///
/// Faktisk API-struktur (verifierad 2026-03-13):
///   GET https://api.spela.svenskaspel.se/draw/1/{game}/draws
///   Svar: { "draws": [ { drawNumber, regCloseTime, currentNetSale, drawEvents: [...] } ] }
///   Odds-format: { "one": "4,75", "x": "4,40", "two": "1,70" }  (komma som decimaltecken)
///   Fördelning:  svenskaFolket: { "one": "17", "x": "19", "two": "64" }  (heltal i procent)
/// </summary>
public partial class DrawService : IDrawService
{
    private readonly SvenskaSpelClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<DrawService> _logger;

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private const string CacheKeyPrefix = "draws_";

    // Svenska Spels API använder kommatecken som decimalseparator i odds-strängar
    private static readonly CultureInfo SwedishCulture = new("sv-SE");

    public DrawService(SvenskaSpelClient client, IMemoryCache cache, ILogger<DrawService> logger)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Draw> GetCurrentDrawAsync(string game)
    {
        var draws = await GetDrawsAsync(game);

        // Mellan omgångar (t.ex. efter lördagens stängning) har Svenska Spel ingen omgång alls
        if (draws.Count == 0)
            throw new NoOpenDrawException(game);

        // Returnera den omgång som stänger närmast i framtiden (eller den senaste)
        var current = draws
            .OrderBy(d => d.CloseTime)
            .FirstOrDefault(d => d.CloseTime > DateTime.UtcNow)
            ?? draws.OrderByDescending(d => d.CloseTime).First();

        return current;
    }

    /// <inheritdoc />
    public async Task<List<Draw>> GetDrawsAsync(string game)
    {
        var cacheKey = $"{CacheKeyPrefix}{game.ToLowerInvariant()}";

        if (_cache.TryGetValue(cacheKey, out List<Draw>? cached) && cached is not null)
        {
            _logger.LogDebug("Returnerar cachad data för spel: {Game}", game);
            return cached;
        }

        _logger.LogInformation("Hämtar färsk data från Svenska Spels API för spel: {Game}", game);
        var json = await _client.GetDrawsJsonAsync(game);
        var draws = MapDraws(json, game);

        _cache.Set(cacheKey, draws, CacheDuration);
        return draws;
    }

    /// <inheritdoc />
    public async Task<List<RoundMatchDto>> GetRoundMatchesAsync(string game, string drawNumber)
    {
        var cacheKey = $"matches_{game.ToLowerInvariant()}_{drawNumber}";
        if (_cache.TryGetValue(cacheKey, out List<RoundMatchDto>? cached) && cached is not null) return cached;

        var json = await _client.GetDrawByNumberJsonAsync(game, drawNumber);
        var matches = MapMatches(json?["draw"]?["drawEvents"]?.AsArray())
            .OrderBy(m => m.EventNumber)
            .Select(m => new RoundMatchDto(m.EventNumber, m.HomeTeam, m.AwayTeam))
            .ToList();
        if (matches.Count > 0) _cache.Set(cacheKey, matches, TimeSpan.FromHours(1));
        return matches;
    }

    // ---------------------------------------------------------------------------
    // Privat mappning: Svenska Spels JSON → egna modeller
    // ---------------------------------------------------------------------------

    private List<Draw> MapDraws(JsonNode? json, string game)
    {
        var result = new List<Draw>();

        var drawsArray = json?["draws"]?.AsArray();
        if (drawsArray is null)
        {
            _logger.LogWarning("Oväntad JSON-struktur – ingen 'draws'-array hittades.");
            return result;
        }

        foreach (var drawNode in drawsArray)
        {
            try
            {
                var draw = MapDraw(drawNode, game);
                if (draw is not null)
                    result.Add(draw);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kunde inte mappa omgång från JSON.");
            }
        }

        return result;
    }

    private Draw? MapDraw(JsonNode? node, string game)
    {
        if (node is null) return null;

        // drawNumber är ett heltal i API:t
        var drawNumber = node["drawNumber"]?.GetValue<int>().ToString() ?? "okänd";

        // Stängningstid – fältet heter "regCloseTime" (ISO 8601 med tidszon)
        var closeTimeStr = node["regCloseTime"]?.GetValue<string>() ?? string.Empty;
        var closeTime = DateTime.TryParse(closeTimeStr, null, DateTimeStyles.RoundtripKind, out var ct)
            ? ct.ToUniversalTime()
            : DateTime.UtcNow;

        // Omsättning – "currentNetSale" är en sträng med kommatecken: "6210704,00"
        // Jackpot är separat och kan saknas (fund-objekt) – vi visar omsättningen istället
        var netSaleStr = node["currentNetSale"]?.GetValue<string>() ?? "0";
        var netSale = ParseSwedishDecimal(netSaleStr);

        var jackpot = node["fund"]?["jackpotAmount"] is { } jpNode
            ? ParseSwedishDecimal(jpNode.GetValue<string>())
            : 0m;

        // Använd jackpot om den finns, annars omsättning
        var displayAmount = jackpot > 0 ? jackpot : netSale;

        // Radpris – "rowPrice": "1,00"
        var rowPrice = ParseSwedishDecimal(node["rowPrice"]?.GetValue<string>());
        if (rowPrice <= 0) rowPrice = 1m;

        // Matcher ligger i "drawEvents" (inte "events")
        var matches = MapMatches(node["drawEvents"]?.AsArray());

        return new Draw(drawNumber, game, closeTime, displayAmount, matches,
            Turnover: netSale, JackpotAmount: jackpot, RowPrice: rowPrice);
    }

    private List<Match> MapMatches(JsonArray? drawEvents)
    {
        var matches = new List<Match>();
        if (drawEvents is null) return matches;

        _logger.LogInformation("Antal drawEvents att mappa: {Count}", drawEvents.Count);

        foreach (var eventNode in drawEvents)
        {
            try
            {
                var match = MapMatch(eventNode);
                if (match is not null)
                    matches.Add(match);
            }
            catch (Exception ex)
            {
                var eventNum = eventNode?["eventNumber"]?.ToString() ?? "?";
                _logger.LogError(ex, "Kunde inte mappa match #{EventNumber}: {Message}", eventNum, ex.Message);
            }
        }

        _logger.LogInformation("Mappade {Mapped} av {Total} matcher.", matches.Count, drawEvents.Count);
        return matches;
    }

    private Match? MapMatch(JsonNode? node)
    {
        if (node is null) return null;

        var eventNumber = node["eventNumber"]?.GetValue<int>() ?? 0;

        // Lagnamn hämtas från match.participants (typ "home"/"away")
        var participants = node["match"]?["participants"]?.AsArray();
        var homeTeam = participants?.FirstOrDefault(p => p?["type"]?.GetValue<string>() == "home")?["name"]?.GetValue<string>()
                       ?? ParseHomeFromDescription(node["eventDescription"]?.GetValue<string>());

        var awayTeam = participants?.FirstOrDefault(p => p?["type"]?.GetValue<string>() == "away")?["name"]?.GetValue<string>()
                       ?? ParseAwayFromDescription(node["eventDescription"]?.GetValue<string>());

        // Starttid – fältet heter "matchStart" under match-objektet
        var startTimeStr = node["match"]?["matchStart"]?.GetValue<string>() ?? string.Empty;
        var startTime = DateTime.TryParse(startTimeStr, null, DateTimeStyles.RoundtripKind, out var st)
            ? st.ToUniversalTime()
            : DateTime.UtcNow;

        // Odds – format: { "one": "4,75", "x": "4,40", "two": "1,70" }
        var oddsNode = node["odds"];
        var odds = new Odds(
            Home: ParseSwedishDecimal(oddsNode?["one"]?.GetValue<string>()),
            Draw: ParseSwedishDecimal(oddsNode?["x"]?.GetValue<string>()),
            Away: ParseSwedishDecimal(oddsNode?["two"]?.GetValue<string>())
        );

        // Spelarfördelning – "svenskaFolket": { "one": "17", "x": "19", "two": "64" }
        var sf = node["svenskaFolket"];
        Distribution? distribution = null;
        if (sf is not null)
        {
            distribution = new Distribution(
                Home: ParseSwedishDecimal(sf["one"]?.GetValue<string>()),
                Draw: ParseSwedishDecimal(sf["x"]?.GetValue<string>()),
                Away: ParseSwedishDecimal(sf["two"]?.GetValue<string>())
            );
        }

        return new Match(eventNumber, homeTeam, awayTeam, startTime, odds, distribution, ReadLottery(node));
    }

    /// <summary>
    /// En struken match lottas, och chanserna står i kommentaren: "Procentfördelning vid lottning: 57-24-19"
    /// eller "Fördelning vid lottning: 5-5-6". null om matchen spelas eller om chanserna inte är kända.
    /// </summary>
    public static Distribution? ReadLottery(JsonNode node)
    {
        if (node["cancelled"] is not JsonValue flag || !flag.TryGetValue(out bool cancelled) || !cancelled) return null;
        var m = LotteryPattern().Match(node["eventComment"]?.ToString() ?? "");
        if (!m.Success) return null;
        var parts = Enumerable.Range(1, 3).Select(i => decimal.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
        return parts.Sum() > 0 ? new Distribution(parts[0], parts[1], parts[2]) : null;
    }

    [GeneratedRegex(@"lottning\D*?(\d{1,3})\s*-\s*(\d{1,3})\s*-\s*(\d{1,3})", RegexOptions.IgnoreCase)]
    private static partial Regex LotteryPattern();

    // ---------------------------------------------------------------------------
    // Hjälpmetoder
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Parsar ett tal med svensk formatering (komma som decimalseparator).
    /// Exempel: "4,75" → 4.75, "6210704,00" → 6210704.00
    /// </summary>
    private static decimal ParseSwedishDecimal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0m;
        if (decimal.TryParse(value, NumberStyles.Number, SwedishCulture, out var result))
            return result;
        // Fallback: prova med invariant kultur (punkt som decimaltecken)
        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var fallback))
            return fallback;
        return 0m;
    }

    // Extraherar hemmalaget ur "Hemmalag - Bortalag"-beskrivning
    private static string ParseHomeFromDescription(string? desc)
    {
        if (string.IsNullOrEmpty(desc)) return "Okänt lag";
        var idx = desc.IndexOf(" - ", StringComparison.Ordinal);
        return idx > 0 ? desc[..idx].Trim() : desc;
    }

    // Extraherar bortalaget ur "Hemmalag - Bortalag"-beskrivning
    private static string ParseAwayFromDescription(string? desc)
    {
        if (string.IsNullOrEmpty(desc)) return "Okänt lag";
        var idx = desc.IndexOf(" - ", StringComparison.Ordinal);
        return idx > 0 ? desc[(idx + 3)..].Trim() : desc;
    }
}

/// <summary>Svenska Spel har ingen omgång öppen för spelet just nu. Blir 404 i API:t.</summary>
public class NoOpenDrawException(string game) : Exception(
    $"Ingen öppen {(game.Equals("europatipset", StringComparison.OrdinalIgnoreCase) ? "Europatips" : "Stryktips")}omgång just nu – nästa öppnar snart.");
