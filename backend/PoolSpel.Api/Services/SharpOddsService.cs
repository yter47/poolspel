using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;

namespace PoolSpel.Api.Services;

/// <summary>
/// Marginalfria sannolikheter från en skarp marknad för en match.
/// OneXTwo = [hemma, oavgjort, borta]; OverByLine: linje (t.ex. 2,5) → chans för över.
/// </summary>
public sealed record SharpPrices(
    string Source, DateTime UpdatedAt, double[]? OneXTwo, IReadOnlyDictionary<double, double> OverByLine,
    IReadOnlyDictionary<double, (string Source, DateTime UpdatedAt)>? LineSources = null, DateTime? Start = null);

/// <summary>En ligas hämtade odds. Läs matcher via SharpOddsService.Find.</summary>
public sealed record SharpLeague(List<JsonNode> Events, DateTime FetchedAt);

/// <summary>Krediterna gäller hela kontot, så räknaren delas mellan alla anrop (singleton).</summary>
public sealed class OddsApiCredits
{
    public int? Remaining { get; private set; }
    public DateTime CheckedAt { get; private set; } = DateTime.MinValue;

    /// <summary>null = okänt. Hellre det än ett gammalt saldo.</summary>
    public void Set(int? remaining, DateTime now) => (Remaining, CheckedAt) = (remaining, now);
}

/// <summary>Status för de skarpa oddsen i en analys (visas i appen).</summary>
public sealed record SharpStatus(bool Configured, int? Remaining, string? Message);

/// <summary>
/// Hämtar skarpa odds (Betfair-börsen, Pinnacle, Matchbook) från The Odds API och räknar fram
/// marginalfria sannolikheter. Backtestet visade att Betfair-börsens pris utan marginal stämmer med
/// utfallen (förväntat −8,0 %, utfall −8,4 % på 54 513 spel), till skillnad från vår egen modell.
///
/// Sparsamt med krediter: en liga hämtas högst var tionde minut, bara när en analys behöver den,
/// och hämtningen stoppas när det är få krediter kvar i månaden.
/// </summary>
public class SharpOddsService
{
    private static readonly TimeSpan OddsCache = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureCache = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CreditsMaxAge = TimeSpan.FromHours(1);
    /// <summary>Två marknader (h2h och totals) i en region.</summary>
    public const int CreditsPerFetch = 2;
    private static readonly SemaphoreSlim FetchLock = new(1, 1);

    /// <summary>Börspris räknas som likvitt om skillnaden mellan köp och sälj är högst så här stor.</summary>
    public const double MaxExchangeSpread = 0.10;

    /// <summary>Oddsets ligor (Kambi-sökväg) → The Odds API:s sportnyckel.</summary>
    public static readonly IReadOnlyDictionary<string, string> SportKeys = new Dictionary<string, string>
    {
        ["england/premier_league"] = "soccer_epl",
        ["england/the_championship"] = "soccer_efl_champ",
        ["england/league_one"] = "soccer_england_league1",
        ["england/league_two"] = "soccer_england_league2",
        ["england/fa_cup"] = "soccer_fa_cup",
        ["england/efl_cup"] = "soccer_england_efl_cup",
        ["spain/la_liga"] = "soccer_spain_la_liga",
        ["spain/la_liga_2"] = "soccer_spain_segunda_division",
        ["italy/serie_a"] = "soccer_italy_serie_a",
        ["italy/serie_b"] = "soccer_italy_serie_b",
        ["germany/bundesliga"] = "soccer_germany_bundesliga",
        ["germany/2__bundesliga"] = "soccer_germany_bundesliga2",
        ["germany/3__liga"] = "soccer_germany_liga3",
        ["germany/dfb_pokal"] = "soccer_germany_dfb_pokal",
        ["france/ligue_1"] = "soccer_france_ligue_one",
        ["france/ligue_2"] = "soccer_france_ligue_two",
        ["france/coupe_de_france"] = "soccer_france_coupe_de_france",
        ["netherlands/eredivisie"] = "soccer_netherlands_eredivisie",
        ["portugal/primeira_liga"] = "soccer_portugal_primeira_liga",
        ["belgium/jupiler_pro_league"] = "soccer_belgium_first_div",
        ["turkey/super_lig"] = "soccer_turkey_super_league",
        ["scotland/scottish_premiership"] = "soccer_spl",
        ["greece/super_league"] = "soccer_greece_super_league",
        ["switzerland/super_league"] = "soccer_switzerland_superleague",
        ["austria/bundesliga"] = "soccer_austria_bundesliga",
        ["denmark/superligaen"] = "soccer_denmark_superliga",
        ["norway/eliteserien"] = "soccer_norway_eliteserien",
        ["sweden/allsvenskan"] = "soccer_sweden_allsvenskan",
        ["sweden/superettan"] = "soccer_sweden_superettan",
        ["poland/ekstraklasa"] = "soccer_poland_ekstraklasa",
        ["saudi_arabia/professional_league"] = "soccer_saudi_arabia_pro_league",
        ["australia/a-league"] = "soccer_australia_aleague",
        ["usa/mls"] = "soccer_usa_mls",
        ["champions_league"] = "soccer_uefa_champs_league",
        ["europa_league"] = "soccer_uefa_europa_league",
        ["conference_league"] = "soccer_uefa_europa_conference_league",
        ["uefa_nations_league"] = "soccer_uefa_nations_league",
    };

    private readonly OddsApiClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<SharpOddsService> _logger;
    private readonly int _minRemaining;
    private readonly TimeProvider _time;
    private readonly OddsApiCredits _credits;
    private string? _message;

    public SharpOddsService(OddsApiClient client, IMemoryCache cache, IConfiguration configuration,
        ILogger<SharpOddsService> logger, TimeProvider time, OddsApiCredits credits)
    {
        _time = time;
        _credits = credits;
        _client = client;
        _cache = cache;
        _logger = logger;
        _minRemaining = configuration.GetValue("OddsApi:MinRemaining", 20);
    }

    public SharpStatus Status => new(_client.HasKey, _credits.Remaining, _message);

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>Skarpa priser för en match, eller null om ligan inte täcks eller matchen inte hittas.</summary>
    public async Task<SharpPrices?> GetAsync(string leaguePath, string home, string away, DateTime start)
    {
        if (!_client.HasKey) return null;
        if (!SportKeys.TryGetValue(leaguePath, out var sport))
        {
            _message = "Ligan finns inte hos börsen";
            return null;
        }
        var (league, _) = await GetLeagueAsync(sport);
        if (league is null) return null;
        var (found, prices) = Find(league, home, away, start);
        if (!found) _message = "Matchen hittades inte hos börsen";
        return prices;
    }

    /// <summary>Matchen i redan hämtade odds. JsonNode tål inte samtidig läsning, därav låset.</summary>
    public static (bool Found, SharpPrices? Prices) Find(SharpLeague league, string home, string away, DateTime start)
    {
        lock (league)
        {
            var ev = FindEvent(league.Events, home, away, start);
            return ev is null ? (false, null) : (true, Prices(ev, league.FetchedAt));
        }
    }

    /// <summary>Ligans odds om de redan är hämtade (kostar inget).</summary>
    public SharpLeague? Peek(string leaguePath) =>
        SportKeys.TryGetValue(leaguePath, out var sport) && _cache.TryGetValue($"sharp_{sport}", out SharpLeague? cached)
            ? cached : null;

    /// <summary>Ligans odds, hämtade vid behov. Cost = null om inget anrop gjordes (cachen räckte).</summary>
    public async Task<(SharpLeague? League, int? Cost)> FetchAsync(string leaguePath) =>
        SportKeys.TryGetValue(leaguePath, out var sport) ? await GetLeagueAsync(sport) : (null, null);

    /// <summary>
    /// Krediter kvar, kontrollerade med ett gratisanrop om uppgiften är äldre än en timme (saldot nollställs
    /// varje månad, och nyckeln kan användas på annat håll). Null om saldot är okänt.
    /// </summary>
    public async Task<int?> CheckRemainingAsync()
    {
        var age = Now - _credits.CheckedAt;
        if (age < (_credits.Remaining is null ? FailureCache : CreditsMaxAge)) return _credits.Remaining;
        _credits.Set(await _client.GetRemainingAsync(), Now);
        return _credits.Remaining;
    }

    private async Task<(SharpLeague? League, int? Cost)> GetLeagueAsync(string sport)
    {
        var key = $"sharp_{sport}";
        if (_cache.TryGetValue(key, out SharpLeague? cached)) return (cached, null);

        await FetchLock.WaitAsync();
        try
        {
            if (_cache.TryGetValue(key, out cached)) return (cached, null);
            if (_credits.Remaining < _minRemaining && await CheckRemainingAsync() is int left && left < _minRemaining)
            {
                _message = $"Bara {left} anrop kvar denna månad – sparas";
                return (null, null);
            }
            var (events, remaining, cost) = await _client.GetOddsAsync(sport);
            if (remaining is not null) _credits.Set(remaining, Now);
            if (events is null)
            {
                _message = "Börsoddsen gick inte att hämta";
                _cache.Set(key, (SharpLeague?)null, FailureCache);
                // Okänd kostnad (t.ex. timeout) räknas som full: servern kan ha tagit betalt
                return (null, cost ?? CreditsPerFetch);
            }
            var result = new SharpLeague(events.Where(e => e is not null).Select(e => e!).ToList(), Now);
            _cache.Set(key, (SharpLeague?)result, OddsCache);
            _logger.LogInformation("Skarpa odds för {Sport}: {Count} matcher, {Remaining} anrop kvar",
                sport, result.Events.Count, _credits.Remaining);
            _message = null;
            return (result, cost ?? CreditsPerFetch);
        }
        finally
        {
            FetchLock.Release();
        }
    }

    /// <summary>Matchen med rätt avsparkstid (±3 h) och bäst sammanlagd namnlikhet för båda lagen.</summary>
    public static JsonNode? FindEvent(IEnumerable<JsonNode> events, string home, string away, DateTime start)
    {
        JsonNode? best = null;
        double bestScore = 0;
        foreach (var e in events)
        {
            if (e["commence_time"]?.GetValue<DateTime>() is not DateTime t ||
                Math.Abs((t.ToUniversalTime() - start.ToUniversalTime()).TotalHours) > 3) continue;
            double h = TeamMatcher.Score(home, e["home_team"]?.GetValue<string>() ?? "");
            double a = TeamMatcher.Score(away, e["away_team"]?.GetValue<string>() ?? "");
            if (h < 0.3 || a < 0.3) continue;
            if (h + a > bestScore) { bestScore = h + a; best = e; }
        }
        return best;
    }

    /// <summary>
    /// 1X2: Betfair-börsens mittpris (köp/sälj) om marknaden är likvid, annars Pinnacle, annars Matchbook.
    /// Över/under: halva linjer från Pinnacle, Betfair eller Matchbook, utan marginal.
    /// </summary>
    public static SharpPrices? Prices(JsonNode ev, DateTime fetchedAt)
    {
        var homeName = ev["home_team"]?.GetValue<string>() ?? "";
        var awayName = ev["away_team"]?.GetValue<string>() ?? "";
        var books = (ev["bookmakers"] as JsonArray ?? []).Where(b => b is not null)
            .ToDictionary(b => b!["key"]!.GetValue<string>(), b => b!);

        double[]? Outcomes(JsonNode? market)
        {
            var outs = market?["outcomes"] as JsonArray;
            if (outs is null) return null;
            double Price(Func<string, bool> pred) => outs
                .Where(o => o is not null && pred(o["name"]?.GetValue<string>() ?? ""))
                .Select(o => o!["price"]?.GetValue<double>() ?? 0).FirstOrDefault();
            var r = new[] { Price(n => n == homeName), Price(n => n == "Draw"), Price(n => n == awayName) };
            return r.All(x => x > 1) ? r : null;
        }
        JsonNode? Market(JsonNode book, string key) =>
            (book["markets"] as JsonArray)?.FirstOrDefault(m => m?["key"]?.GetValue<string>() == key);
        DateTime Updated(JsonNode book) => book["last_update"]?.GetValue<DateTime>().ToUniversalTime() ?? fetchedAt;

        double[]? oneXTwo = null;
        string? source = null;
        DateTime updated = fetchedAt;

        if (books.TryGetValue("betfair_ex_eu", out var bf) &&
            Outcomes(Market(bf, "h2h")) is { } back && Outcomes(Market(bf, "h2h_lay")) is { } lay &&
            ExchangeFair(back, lay) is { } fair)
        {
            (oneXTwo, source, updated) = (fair, "Betfair-börsen", Updated(bf));
        }
        else if (books.TryGetValue("pinnacle", out var pin) && Outcomes(Market(pin, "h2h")) is { } po)
        {
            (oneXTwo, source, updated) = (GoalModel.Devig(po), "Pinnacle", Updated(pin));
        }
        else if (books.TryGetValue("matchbook", out var mb) &&
                 Outcomes(Market(mb, "h2h")) is { } mback && Outcomes(Market(mb, "h2h_lay")) is { } mlay &&
                 ExchangeFair(mback, mlay) is { } mfair)
        {
            (oneXTwo, source, updated) = (mfair, "Matchbook-börsen", Updated(mb));
        }

        var overByLine = new Dictionary<double, double>();
        var lineSources = new Dictionary<double, (string, DateTime)>();
        foreach (var key in new[] { "pinnacle", "betfair_ex_eu", "matchbook" })
        {
            if (!books.TryGetValue(key, out var book) || Market(book, "totals")?["outcomes"] is not JsonArray outs) continue;
            foreach (var g in outs.Where(o => o?["point"] is not null).GroupBy(o => o!["point"]!.GetValue<double>()))
            {
                if (overByLine.ContainsKey(g.Key) || Math.Abs(g.Key % 1) != 0.5) continue;
                double over = g.Where(o => o!["name"]?.GetValue<string>() == "Over").Select(o => o!["price"]!.GetValue<double>()).FirstOrDefault();
                double under = g.Where(o => o!["name"]?.GetValue<string>() == "Under").Select(o => o!["price"]!.GetValue<double>()).FirstOrDefault();
                if (over > 1 && under > 1 && 1 / over + 1 / under < 1.08)
                {
                    overByLine[g.Key] = GoalModel.Devig([over, under])[0];
                    var name = key == "pinnacle" ? "Pinnacle" : key == "matchbook" ? "Matchbook-börsen" : "Betfair-börsen";
                    lineSources[g.Key] = (name, Updated(book));
                    source ??= name;
                }
            }
        }

        if (oneXTwo is null && overByLine.Count == 0) return null;
        return new SharpPrices(source!, updated, oneXTwo, overByLine, lineSources,
            ev["commence_time"]?.GetValue<DateTime>().ToUniversalTime());
    }

    /// <summary>
    /// Rättvist pris ur börsens köp- (back) och säljodds (lay): mitten i sannolikhet, normaliserat.
    /// Null om någon spread är större än <see cref="MaxExchangeSpread"/> (tunn marknad).
    /// </summary>
    public static double[]? ExchangeFair(double[] back, double[] lay)
    {
        if (back.Length != lay.Length) return null;
        var mid = new double[back.Length];
        for (int i = 0; i < back.Length; i++)
        {
            if (back[i] <= 1 || lay[i] < back[i] || lay[i] / back[i] - 1 > MaxExchangeSpread) return null;
            mid[i] = (1 / back[i] + 1 / lay[i]) / 2;
        }
        double t = mid.Sum();
        return t is < 0.95 or > 1.08 ? null : mid.Select(x => x / t).ToArray();
    }
}
