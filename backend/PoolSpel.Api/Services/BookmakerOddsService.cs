using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>Ett utfall hos ett annat spelbolag, med det som krävs för att veta att det är samma spel.</summary>
public sealed record BookmakerOutcome(double Odds, long CriterionId, string Type, int? Line, string? Participant);

/// <summary>
/// Odds från fler svenska bolag. De använder samma leverantör (Kambi) som Oddset, och matcher och
/// utfall har samma id hos alla. Därför behövs ingen gissning på lagnamn, och inga krediter hos odds-API:t.
///
/// Byter ett bolag leverantör försvinner bara dess odds – resten fungerar som vanligt.
/// </summary>
public class BookmakerOddsService
{
    public const string Oddset = "oddset";
    public const string Best = "best";

    /// <summary>Nyckel i appen → operatör hos Kambi. Oddset hämtas av OddsetService.</summary>
    public static readonly IReadOnlyDictionary<string, string> Operators = new Dictionary<string, string>
    {
        ["betmgm"] = "betmgmse",
        ["leovegas"] = "leose",
        ["unibet"] = "ubse",
        ["expekt"] = "expektse",
    };

    /// <summary>Matcher per anrop (varje match är cirka 30 kB komprimerad).</summary>
    private const int BatchSize = 10;
    private static readonly TimeSpan PriceCache = TimeSpan.FromMinutes(2);
    private static readonly SemaphoreSlim Throttle = new(4, 4);

    private readonly OddsetClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<BookmakerOddsService> _logger;

    public BookmakerOddsService(OddsetClient client, IMemoryCache cache, ILogger<BookmakerOddsService> logger)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
    }

    public static bool IsValidChoice(string? key) =>
        key is null or Best or Oddset || Operators.ContainsKey(key);

    /// <summary>
    /// Match → bolag → utfalls-id → odds. Ett bolag som inte svarar eller saknar matchen finns inte med.
    /// </summary>
    public async Task<Dictionary<long, Dictionary<string, Dictionary<long, BookmakerOutcome>>>> GetAsync(
        IReadOnlyCollection<long> eventIds)
    {
        var fetched = await Task.WhenAll(Operators.Select(async op =>
            (Bookmaker: op.Key, Events: await GetForOperatorAsync(op.Key, op.Value, eventIds))));

        var result = eventIds.Distinct().ToDictionary(id => id, _ => new Dictionary<string, Dictionary<long, BookmakerOutcome>>());
        foreach (var (bookmaker, events) in fetched)
            foreach (var (id, outcomes) in events)
                result[id][bookmaker] = outcomes;
        return result;
    }

    private async Task<Dictionary<long, Dictionary<long, BookmakerOutcome>>> GetForOperatorAsync(
        string bookmaker, string operatorKey, IReadOnlyCollection<long> eventIds)
    {
        var result = new Dictionary<long, Dictionary<long, BookmakerOutcome>>();
        var missing = new List<long>();
        foreach (var id in eventIds.Distinct())
        {
            if (_cache.TryGetValue(Key(bookmaker, id), out Dictionary<long, BookmakerOutcome>? hit) && hit is not null)
                result[id] = hit;
            else
                missing.Add(id);
        }

        await Task.WhenAll(missing.Chunk(BatchSize).Select(async batch =>
        {
            await Throttle.WaitAsync();
            try
            {
                var parsed = Parse(await _client.GetOffersAsync(operatorKey, batch));
                foreach (var id in batch)
                {
                    if (!parsed.TryGetValue(id, out var outcomes)) continue;
                    _cache.Set(Key(bookmaker, id), outcomes, PriceCache);
                    lock (result) result[id] = outcomes;
                }
            }
            // Ett bolag som krånglar får aldrig stoppa analysen – det redovisas som saknat
            catch (Exception ex)
            {
                _logger.LogWarning("Odds från {Bookmaker} saknas: {Message}", bookmaker, ex.Message);
            }
            finally { Throttle.Release(); }
        }));
        return result;
    }

    private static string Key(string bookmaker, long id) => $"bookmaker_{bookmaker}_{id}";

    /// <summary>Öppna utfall per match. Stängda spel och utfall tas inte med.</summary>
    public static Dictionary<long, Dictionary<long, BookmakerOutcome>> Parse(JsonNode? root)
    {
        var result = new Dictionary<long, Dictionary<long, BookmakerOutcome>>();
        foreach (var b in root?["betOffers"]?.AsArray() ?? [])
        {
            if (b?["eventId"]?.GetValue<long>() is not long eventId) continue;
            if (b["suspended"]?.GetValue<bool>() == true) continue;
            foreach (var o in b["outcomes"]?.AsArray() ?? [])
            {
                if (o?["odds"] is null || o["status"]?.GetValue<string>() is { } s && s != "OPEN") continue;
                if (!result.TryGetValue(eventId, out var outcomes)) result[eventId] = outcomes = [];
                outcomes[o["id"]!.GetValue<long>()] = new BookmakerOutcome(
                    o["odds"]!.GetValue<int>() / 1000.0,
                    b["criterion"]?["id"]?.GetValue<long>() ?? 0,
                    o["type"]?.GetValue<string>() ?? "",
                    o["line"]?.GetValue<int>(),
                    o["participant"]?.GetValue<string>()?.Trim());
            }
        }
        return result;
    }

    /// <summary>
    /// Förväntat värde vid ett annat odds, med samma bedömning av chansen. För "Pengarna tillbaka vid
    /// oavgjort" är Probability vinst + oavgjort, så vinstchansen löses ut ur Ev = v·odds + oavgjort − 1.
    /// </summary>
    public static double EvAt(OddsetSelection s, double odds)
    {
        if (s.Kind != "dnb") return Math.Round(s.Probability * odds - 1, 4);
        double baseOdds = (double)s.Odds;
        if (baseOdds <= 1) return s.Ev;
        double win = (s.Ev + 1 - s.Probability) / (baseOdds - 1);
        return Math.Round(s.Ev + win * (odds - baseOdds), 4);
    }

    /// <summary>Spelet som det ser ut hos valt bolag. "best"/null = högst odds. null = bolaget har inte spelet.</summary>
    public static OddsetSelection? At(OddsetSelection s, string? choice)
    {
        var prices = s.Prices ?? [new BookmakerPrice(Oddset, s.Odds, s.Ev)];
        var price = choice is null or Best
            ? prices.MaxBy(p => p.Odds)
            : prices.FirstOrDefault(p => p.Bookmaker == choice);
        return price is null ? null : s with { Odds = price.Odds, Ev = price.Ev };
    }

    public static double BestEv(OddsetSelection s) => s.Prices is { Count: > 0 } p ? p.Max(x => x.Ev) : s.Ev;
}
