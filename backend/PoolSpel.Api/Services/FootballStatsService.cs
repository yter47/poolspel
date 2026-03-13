using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>
/// Hämtar matchstatistik från API-Football och cachar resultaten.
/// Hanterar lagnamns-normalisering och graciös felhantering vid API-begränsningar.
/// </summary>
public class FootballStatsService : IFootballStatsService
{
    private readonly ApiFootballClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<FootballStatsService> _logger;

    // Team-ID cache: lagnamn → API-Football team-ID
    private readonly Dictionary<string, int> _teamIdCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan StatsCacheDuration = TimeSpan.FromMinutes(60);
    private const string CacheKeyPrefix = "stats_";

    public FootballStatsService(ApiFootballClient client, IMemoryCache cache, ILogger<FootballStatsService> logger)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<MatchStats?> GetMatchStatsAsync(string homeTeam, string awayTeam, DateTime matchDate)
    {
        var cacheKey = $"{CacheKeyPrefix}{homeTeam}_{awayTeam}";

        if (_cache.TryGetValue(cacheKey, out MatchStats? cached) && cached is not null)
        {
            _logger.LogDebug("Returnerar cachad statistik för {Home} vs {Away}", homeTeam, awayTeam);
            return cached;
        }

        try
        {
            var normalizedHome = TeamNameMapper.Normalize(homeTeam);
            var normalizedAway = TeamNameMapper.Normalize(awayTeam);

            _logger.LogInformation("Hämtar statistik för {Home} vs {Away}", normalizedHome, normalizedAway);

            var homeId = await GetTeamIdAsync(normalizedHome);
            var awayId = await GetTeamIdAsync(normalizedAway);

            if (homeId is null || awayId is null)
            {
                _logger.LogWarning("Kunde inte hitta lag-ID: {Home}={HomeId}, {Away}={AwayId}",
                    normalizedHome, homeId, normalizedAway, awayId);
                return null;
            }

            // Hämta form, H2H parallellt
            var homeFixturesTask = _client.GetLastFixturesAsync(homeId.Value);
            var awayFixturesTask = _client.GetLastFixturesAsync(awayId.Value);
            var h2hTask = _client.GetHeadToHeadAsync(homeId.Value, awayId.Value);

            await Task.WhenAll(homeFixturesTask, awayFixturesTask, h2hTask);

            var homeForm = ExtractForm(homeFixturesTask.Result, homeId.Value);
            var awayForm = ExtractForm(awayFixturesTask.Result, awayId.Value);
            var (homeXg, awayXgH2H) = ExtractXgAverages(homeFixturesTask.Result, homeId.Value);
            var (awayXg, _) = ExtractXgAverages(awayFixturesTask.Result, awayId.Value);
            var h2h = ExtractH2H(h2hTask.Result);

            var stats = new MatchStats(
                HomeTeam: homeTeam,
                AwayTeam: awayTeam,
                HomeForm: homeForm,
                AwayForm: awayForm,
                HeadToHead: h2h,
                HomeXgAvg: homeXg,
                AwayXgAvg: awayXg,
                HomeLeaguePosition: null,  // utökas i iteration 3
                AwayLeaguePosition: null,
                HomeInjuries: 0,           // utökas i iteration 3
                AwayInjuries: 0
            );

            _cache.Set(cacheKey, stats, StatsCacheDuration);
            return stats;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kunde inte hämta statistik för {Home} vs {Away}. Fortsätter utan.", homeTeam, awayTeam);
            return null;
        }
    }

    // ---------------------------------------------------------------------------
    // Privata hjälpmetoder
    // ---------------------------------------------------------------------------

    private async Task<int?> GetTeamIdAsync(string teamName)
    {
        if (_teamIdCache.TryGetValue(teamName, out var cachedId))
            return cachedId;

        var result = await _client.SearchTeamAsync(teamName);
        var teams = result?["response"]?.AsArray();

        if (teams is null || teams.Count == 0)
            return null;

        // Ta det första resultatet
        var teamId = teams[0]?["team"]?["id"]?.GetValue<int>();
        if (teamId.HasValue)
            _teamIdCache[teamName] = teamId.Value;

        return teamId;
    }

    /// <summary>
    /// Extraherar form-sträng (t.ex. "WWDLW") från de senaste fixturerna.
    /// W = vinst, D = oavgjort, L = förlust sett från lagets perspektiv.
    /// </summary>
    private static string ExtractForm(JsonNode? fixturesJson, int teamId)
    {
        var fixtures = fixturesJson?["response"]?.AsArray();
        if (fixtures is null || fixtures.Count == 0) return string.Empty;

        var form = new System.Text.StringBuilder();

        foreach (var fixture in fixtures)
        {
            var homeId = fixture?["teams"]?["home"]?["id"]?.GetValue<int>() ?? 0;
            var homeGoals = fixture?["goals"]?["home"]?.GetValue<int?>() ?? 0;
            var awayGoals = fixture?["goals"]?["away"]?.GetValue<int?>() ?? 0;

            bool isHome = homeId == teamId;
            bool won = isHome ? homeGoals > awayGoals : awayGoals > homeGoals;
            bool drew = homeGoals == awayGoals;

            form.Append(won ? 'W' : drew ? 'D' : 'L');
        }

        return form.ToString();
    }

    /// <summary>
    /// Beräknar genomsnittligt xG per match för ett lag baserat på fixture-statistik.
    /// </summary>
    private static (double teamXg, double opponentXg) ExtractXgAverages(JsonNode? fixturesJson, int teamId)
    {
        var fixtures = fixturesJson?["response"]?.AsArray();
        if (fixtures is null || fixtures.Count == 0) return (0, 0);

        double totalXg = 0;
        double totalOppXg = 0;
        int count = 0;

        foreach (var fixture in fixtures)
        {
            var homeId = fixture?["teams"]?["home"]?["id"]?.GetValue<int>() ?? 0;
            bool isHome = homeId == teamId;

            // xG finns i fixture.score.xg (om tillgängligt)
            var homeXg = fixture?["score"]?["xg"]?["home"]?.GetValue<double?>() ?? 0;
            var awayXg = fixture?["score"]?["xg"]?["away"]?.GetValue<double?>() ?? 0;

            if (homeXg > 0 || awayXg > 0)
            {
                totalXg += isHome ? homeXg : awayXg;
                totalOppXg += isHome ? awayXg : homeXg;
                count++;
            }
        }

        return count > 0 ? (Math.Round(totalXg / count, 2), Math.Round(totalOppXg / count, 2)) : (0, 0);
    }

    /// <summary>
    /// Extraherar head-to-head-resultat.
    /// </summary>
    private static List<H2HResult> ExtractH2H(JsonNode? h2hJson)
    {
        var fixtures = h2hJson?["response"]?.AsArray();
        if (fixtures is null) return [];

        var results = new List<H2HResult>();

        foreach (var fixture in fixtures)
        {
            var date = fixture?["fixture"]?["date"]?.GetValue<string>();
            var homeTeam = fixture?["teams"]?["home"]?["name"]?.GetValue<string>() ?? "";
            var awayTeam = fixture?["teams"]?["away"]?["name"]?.GetValue<string>() ?? "";
            var homeGoals = fixture?["goals"]?["home"]?.GetValue<int?>() ?? 0;
            var awayGoals = fixture?["goals"]?["away"]?.GetValue<int?>() ?? 0;

            if (DateTime.TryParse(date, out var parsedDate))
                results.Add(new H2HResult(parsedDate, homeTeam, awayTeam, homeGoals, awayGoals));
        }

        return results;
    }
}
