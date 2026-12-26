using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Hämtar tidigare omgångars omsättning och utdelning från Svenska Spel och gör en prognos av potten.
///
/// Avgjorda omgångar ändras aldrig, så de sparas i data/omgangar.jsonl och hämtas bara en gång. Första
/// gången blir det högst <see cref="MaxLookBack"/> anrop per spel, därefter ett per ny omgång.
/// </summary>
public class PoolForecastService(
    SvenskaSpelClient client, IMemoryCache cache, IConfiguration configuration, IWebHostEnvironment env,
    ILogger<PoolForecastService> logger)
{
    /// <summary>Räcker till sex omgångar av samma slag även för Europatipset, som växlar mellan helg och vardag.</summary>
    public const int MaxLookBack = 14;

    /// <summary>Så länge väntar vi innan vi frågar igen om en omgång som inte var avgjord.</summary>
    private static readonly TimeSpan UnsettledCache = TimeSpan.FromMinutes(30);

    private static readonly CultureInfo Swedish = new("sv-SE");
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static readonly ConcurrentDictionary<string, Dictionary<(string, int), PastDraw>> Files = new();

    public async Task<PoolForecast> GetAsync(Draw draw)
    {
        var game = draw.Game.ToLowerInvariant();
        var past = int.TryParse(draw.DrawNumber, out var number) ? await PastDrawsAsync(game, number, draw.CloseTime) : [];
        return new PoolForecast(
            (double)draw.Turnover,
            TurnoverForecast.Expected(game, draw.CloseTime, past),
            TurnoverForecast.Rollover(number, past, PayoutRules.For(game, configuration)),
            TurnoverForecast.LogSd(game, draw.CloseTime));
    }

    private async Task<List<PastDraw>> PastDrawsAsync(string game, int drawNumber, DateTime closeTime)
    {
        var found = new List<PastDraw>();
        await Lock.WaitAsync();
        try
        {
            var known = Files.GetOrAdd(HistoryPath, Load);
            for (int number = drawNumber - 1; number >= Math.Max(1, drawNumber - MaxLookBack); number--)
            {
                if (found.Count(p => TurnoverForecast.IsSimilar(game, closeTime, p.CloseTime)) >= TurnoverForecast.Rounds) break;

                if (!known.TryGetValue((game, number), out var past))
                {
                    var unsettledKey = $"unsettled_{game}_{number}";
                    if (cache.TryGetValue(unsettledKey, out _)) continue;

                    past = Read(game, number, await client.GetDrawResultJsonAsync(game, number.ToString(CultureInfo.InvariantCulture)));
                    if (past is null)
                    {
                        cache.Set(unsettledKey, true, UnsettledCache);
                        continue;
                    }
                    known[(game, number)] = past;
                    Save(past);
                }
                found.Add(past);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Prognosen är ett tillägg: optimeringen ska fungera även utan den
            logger.LogWarning(ex, "Kunde inte hämta tidigare omgångar för {Game}, använder de {Count} som är kända", game, found.Count);
        }
        finally
        {
            Lock.Release();
        }
        return found;
    }

    /// <summary>Läser en avgjord omgång. null om den inte är avgjord eller om någon uppgift saknas.</summary>
    public static PastDraw? Read(string game, int number, JsonNode? json)
    {
        if (json?["result"] is not JsonObject result) return null;
        if (!DateTimeOffset.TryParse(result["regCloseTime"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var close)) return null;
        if (!decimal.TryParse(result["currentNetSale"]?.ToString(), NumberStyles.Number, Swedish, out var turnover) || turnover <= 0) return null;

        var prizes = OutcomeParser.Prizes(result);
        var unpaid = new List<int>();
        foreach (var correct in new[] { 13, 12, 11, 10 })
        {
            if (prizes.FirstOrDefault(p => p.Name.StartsWith($"{correct} ", StringComparison.Ordinal)) is not { } prize) return null;
            if (prize.WinAmount == 0) unpaid.Add(correct);
        }
        // Innan beloppen är klara kan alla stå som 0
        if (unpaid.Count == 4) return null;
        return new PastDraw(game, number, close.UtcDateTime, (double)turnover, unpaid);
    }

    // -- Filen med avgjorda omgångar ------------------------------------------

    private string HistoryPath => Path.Combine(env.ContentRootPath,
        configuration["Payout:HistoryPath"] is { Length: > 0 } p ? p : "data/omgangar.jsonl");

    private Dictionary<(string, int), PastDraw> Load(string path)
    {
        var known = new Dictionary<(string, int), PastDraw>();
        try
        {
            if (!File.Exists(path)) return known;
            foreach (var line in File.ReadLines(path))
            {
                // En halvskriven rad ska inte hindra resten från att läsas
                try
                {
                    if (JsonSerializer.Deserialize<PastDraw>(line) is { Game: not null, Unpaid: not null } past)
                        known[(past.Game, past.Number)] = past;
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Kunde inte läsa {Path}", path);
        }
        return known;
    }

    private void Save(PastDraw past)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
            File.AppendAllLines(HistoryPath, [JsonSerializer.Serialize(past)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Kunde inte spara omgång {Number} i {Path}", past.Number, HistoryPath);
        }
    }
}
