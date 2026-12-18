using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>
/// Hämtar matchstatistik från API-Football och cachar resultaten.
///
/// Datapunkter per match:
///   - Form (alla arenor + hem-/bortaspecifik) ur de senaste 10 matcherna
///   - xG per match via /fixtures/statistics ("expected_goals") – fixture-listan saknar xG
///   - Head-to-head-historik
///   - Tabell med hemma-/bortasplit → tabellposition + ligasnitt för hemma-/bortamål
///   - Antal skadade spelare (via next-fixture + injuries)
///   - TeamStrengthInput till Dixon-Coles-modellen (se StrengthEstimator)
///
/// Anropsbudget: xG kostar 1 anrop per fixture, men en avslutad matchs statistik
/// ändras aldrig och cachas därför i 7 dagar. Stäng av med ApiFootball:FetchXgStatistics=false.
/// </summary>
public class FootballStatsService : IFootballStatsService
{
    private readonly ApiFootballClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<FootballStatsService> _logger;
    private readonly bool _fetchXg;
    private readonly int _xgFixturesPerTeam;

    private const int RecentFixtureCount = 10;
    private const int FormLength = 5;

    private static readonly TimeSpan StatsCacheDuration = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan StandingsCacheDuration = TimeSpan.FromHours(6);
    private static readonly TimeSpan FixtureCacheDuration = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan XgCacheDuration = TimeSpan.FromDays(7);
    private static readonly TimeSpan TeamIdCacheDuration = TimeSpan.FromDays(30);

    // Begränsa samtidiga anrop mot API-Football (13 matcher × flera anrop startar parallellt)
    private static readonly SemaphoreSlim XgThrottle = new(4);

    public FootballStatsService(
        ApiFootballClient client, IMemoryCache cache, ILogger<FootballStatsService> logger, IConfiguration configuration)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
        _fetchXg = configuration.GetValue("ApiFootball:FetchXgStatistics", true);
        _xgFixturesPerTeam = Math.Clamp(configuration.GetValue("ApiFootball:XgFixturesPerTeam", 5), 0, RecentFixtureCount);
    }

    /// <inheritdoc />
    public async Task<MatchStats?> GetMatchStatsAsync(string homeTeam, string awayTeam, DateTime matchDate)
    {
        var cacheKey = $"stats_{homeTeam}_{awayTeam}";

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

            var homeFixTask = _client.GetLastFixturesAsync(homeId.Value, RecentFixtureCount);
            var awayFixTask = _client.GetLastFixturesAsync(awayId.Value, RecentFixtureCount);
            var h2hTask = _client.GetHeadToHeadAsync(homeId.Value, awayId.Value);
            var homeNextTask = GetNextFixtureCachedAsync(homeId.Value);
            var awayNextTask = GetNextFixtureCachedAsync(awayId.Value);

            await Task.WhenAll(homeFixTask, awayFixTask, h2hTask, homeNextTask, awayNextTask);

            var homeFixtures = homeFixTask.Result?["response"]?.AsArray() ?? [];
            var awayFixtures = awayFixTask.Result?["response"]?.AsArray() ?? [];

            // Form
            var homeForm = ExtractForm(homeFixtures, homeId.Value, FormLength);
            var awayForm = ExtractForm(awayFixtures, awayId.Value, FormLength);
            var homeFormHome = ExtractForm(homeFixtures, homeId.Value, FormLength, homeOnly: true);
            var awayFormAway = ExtractForm(awayFixtures, awayId.Value, FormLength, awayOnly: true);

            // Senaste matcher med (valfri) xG
            var homeRecentTask = BuildRecentMatchesAsync(homeFixtures, homeId.Value);
            var awayRecentTask = BuildRecentMatchesAsync(awayFixtures, awayId.Value);
            await Task.WhenAll(homeRecentTask, awayRecentTask);
            var homeRecent = homeRecentTask.Result;
            var awayRecent = awayRecentTask.Result;

            var (homeXgAtk, homeXgAgt) = XgAverages(homeRecent);
            var (awayXgAtk, awayXgAgt) = XgAverages(awayRecent);

            var h2h = ExtractH2H(h2hTask.Result);

            // Tabell – välj den liga båda lagen spelar i (inte en cup)
            LeagueTable? table = null;
            var league = DetectLeague(homeFixtures, awayFixtures);
            if (league is { } l)
                table = await GetStandingsCachedAsync(l.LeagueId, l.Season);

            TeamStanding? homeStanding = null, awayStanding = null;
            table?.Teams.TryGetValue(homeId.Value, out homeStanding);
            table?.Teams.TryGetValue(awayId.Value, out awayStanding);

            var strength = StrengthEstimator.Estimate(
                homeRecent, homeStanding, awayRecent, awayStanding,
                table?.HomeGoalsAvg, table?.AwayGoalsAvg, matchDate);

            // Skador
            var homeInjuries = await GetInjuryCountAsync(homeId.Value, homeNextTask.Result);
            var awayInjuries = await GetInjuryCountAsync(awayId.Value, awayNextTask.Result);

            var stats = new MatchStats(
                HomeTeam: homeTeam,
                AwayTeam: awayTeam,
                HomeForm: homeForm,
                AwayForm: awayForm,
                HomeFormHome: homeFormHome,
                AwayFormAway: awayFormAway,
                HeadToHead: h2h,
                HomeXgAvg: homeXgAtk,
                AwayXgAvg: awayXgAtk,
                HomeXgAgainst: homeXgAgt,
                AwayXgAgainst: awayXgAgt,
                HomeLeaguePosition: homeStanding?.Rank,
                AwayLeaguePosition: awayStanding?.Rank,
                HomeInjuries: homeInjuries,
                AwayInjuries: awayInjuries,
                Strength: strength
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
    // Form
    // ---------------------------------------------------------------------------

    private static string ExtractForm(JsonArray fixtures, int teamId, int maxLength,
        bool homeOnly = false, bool awayOnly = false)
    {
        var form = new System.Text.StringBuilder();

        foreach (var fixture in fixtures)
        {
            if (form.Length >= maxLength) break;

            var homeId = fixture?["teams"]?["home"]?["id"]?.GetValue<int>() ?? 0;
            bool isHome = homeId == teamId;

            if (homeOnly && !isHome) continue;
            if (awayOnly && isHome) continue;

            var homeGoals = fixture?["goals"]?["home"]?.GetValue<int?>() ?? 0;
            var awayGoals = fixture?["goals"]?["away"]?.GetValue<int?>() ?? 0;

            bool won = isHome ? homeGoals > awayGoals : awayGoals > homeGoals;
            bool drew = homeGoals == awayGoals;
            form.Append(won ? 'W' : drew ? 'D' : 'L');
        }

        return form.ToString();
    }

    // ---------------------------------------------------------------------------
    // Senaste matcher + xG
    // ---------------------------------------------------------------------------

    private async Task<List<RecentMatch>> BuildRecentMatchesAsync(JsonArray fixtures, int teamId)
    {
        var result = new List<RecentMatch>();
        int xgFetched = 0;

        foreach (var fixture in fixtures)
        {
            var fixtureId = fixture?["fixture"]?["id"]?.GetValue<int?>();
            var dateStr = fixture?["fixture"]?["date"]?.GetValue<string>();
            var homeId = fixture?["teams"]?["home"]?["id"]?.GetValue<int>() ?? 0;
            var homeGoals = fixture?["goals"]?["home"]?.GetValue<int?>();
            var awayGoals = fixture?["goals"]?["away"]?.GetValue<int?>();

            if (homeGoals is null || awayGoals is null) continue;
            if (!DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var date))
                continue;

            bool isHome = homeId == teamId;
            int goalsFor = isHome ? homeGoals.Value : awayGoals.Value;
            int goalsAgainst = isHome ? awayGoals.Value : homeGoals.Value;

            double? xgFor = null, xgAgainst = null;
            if (_fetchXg && fixtureId.HasValue && xgFetched < _xgFixturesPerTeam)
            {
                xgFetched++;
                var xg = await GetFixtureXgCachedAsync(fixtureId.Value);
                if (xg is not null && xg.TryGetValue(teamId, out var own))
                {
                    var opponent = xg.Where(kv => kv.Key != teamId).Select(kv => (double?)kv.Value).FirstOrDefault();
                    if (opponent.HasValue)
                    {
                        xgFor = own;
                        xgAgainst = opponent.Value;
                    }
                }
            }

            result.Add(new RecentMatch(date, isHome, goalsFor, goalsAgainst, xgFor, xgAgainst));
        }

        return result;
    }

    /// <summary>Returnerar lag-ID → xG för en fixture, eller null om xG saknas.</summary>
    private async Task<Dictionary<int, double>?> GetFixtureXgCachedAsync(int fixtureId)
    {
        var cacheKey = $"xg_{fixtureId}";
        if (_cache.TryGetValue(cacheKey, out Dictionary<int, double>? cached))
            return cached;

        await XgThrottle.WaitAsync();
        try
        {
            var json = await _client.GetFixtureStatisticsAsync(fixtureId);
            var xg = ParseFixtureXg(json);
            _cache.Set(cacheKey, xg, XgCacheDuration);
            return xg;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kunde inte hämta xG för fixture {FixtureId}", fixtureId);
            return null;
        }
        finally
        {
            XgThrottle.Release();
        }
    }

    /// <summary>
    /// Parsar svar från /fixtures/statistics:
    /// { response: [ { team: { id }, statistics: [ { type: "expected_goals", value: "1.23" } ] } ] }
    /// </summary>
    public static Dictionary<int, double>? ParseFixtureXg(JsonNode? json)
    {
        var teams = json?["response"]?.AsArray();
        if (teams is null || teams.Count < 2) return null;

        var result = new Dictionary<int, double>();
        foreach (var team in teams)
        {
            var teamId = team?["team"]?["id"]?.GetValue<int?>();
            var statistics = team?["statistics"]?.AsArray();
            if (teamId is null || statistics is null) continue;

            foreach (var stat in statistics)
            {
                var type = stat?["type"]?.GetValue<string>() ?? "";
                if (!type.Equals("expected_goals", StringComparison.OrdinalIgnoreCase) &&
                    !type.Equals("Expected Goals", StringComparison.OrdinalIgnoreCase))
                    continue;

                var value = ParseFlexibleDouble(stat?["value"]);
                if (value is >= 0) result[teamId.Value] = value.Value;
                break;
            }
        }

        return result.Count == 2 ? result : null;
    }

    private static double? ParseFlexibleDouble(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<string>(out var s) &&
                double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    private static (double attack, double against) XgAverages(List<RecentMatch> recent)
    {
        var withXg = recent.Where(r => r.XgFor.HasValue && r.XgAgainst.HasValue).ToList();
        if (withXg.Count == 0) return (0, 0);
        return (Math.Round(withXg.Average(r => r.XgFor!.Value), 2),
                Math.Round(withXg.Average(r => r.XgAgainst!.Value), 2));
    }

    // ---------------------------------------------------------------------------
    // H2H
    // ---------------------------------------------------------------------------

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

    // ---------------------------------------------------------------------------
    // Liga + tabell
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Väljer den liga (och säsong) som förekommer oftast i båda lagens senaste matcher.
    /// Undviker att en cupmatch eller Europaspel avgör vilken tabell som hämtas,
    /// och tar säsongen från datan istället för att gissa (kalenderårsligor som Allsvenskan).
    /// </summary>
    private static (int LeagueId, int Season)? DetectLeague(JsonArray homeFixtures, JsonArray awayFixtures)
    {
        static Dictionary<(int, int), int> Count(JsonArray fixtures)
        {
            var counts = new Dictionary<(int, int), int>();
            foreach (var f in fixtures)
            {
                var id = f?["league"]?["id"]?.GetValue<int?>();
                var season = f?["league"]?["season"]?.GetValue<int?>();
                if (id is null || season is null) continue;
                counts[(id.Value, season.Value)] = counts.GetValueOrDefault((id.Value, season.Value)) + 1;
            }
            return counts;
        }

        var home = Count(homeFixtures);
        var away = Count(awayFixtures);

        var shared = home.Keys.Intersect(away.Keys)
            .OrderByDescending(k => home[k] + away[k])
            .ThenByDescending(k => k.Item2)
            .Select(k => ((int, int)?)k)
            .FirstOrDefault();

        var pick = shared ?? home.OrderByDescending(kv => kv.Value).Select(kv => ((int, int)?)kv.Key).FirstOrDefault();
        return pick is { } p ? (p.Item1, p.Item2) : null;
    }

    private async Task<LeagueTable?> GetStandingsCachedAsync(int leagueId, int season)
    {
        var cacheKey = $"standings_v2_{leagueId}_{season}";
        if (_cache.TryGetValue(cacheKey, out LeagueTable? cached))
            return cached;

        try
        {
            var json = await _client.GetStandingsAsync(leagueId, season);
            var table = ParseStandings(json);
            _cache.Set(cacheKey, table, StandingsCacheDuration);
            return table;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kunde inte hämta standings för liga {LeagueId}", leagueId);
            return null;
        }
    }

    /// <summary>
    /// Parsar standings inkl. hemma-/bortasplit. Alla grupper slås ihop (t.ex. MLS-konferenser).
    /// Ligasnittet räknas som Σ hemmamål / Σ hemmamatcher (resp. borta).
    /// </summary>
    public static LeagueTable? ParseStandings(JsonNode? json)
    {
        var groups = json?["response"]?.AsArray()?.FirstOrDefault()?["league"]?["standings"]?.AsArray();
        if (groups is null) return null;

        var teams = new Dictionary<int, TeamStanding>();
        long homeGoals = 0, homeGames = 0, awayGoals = 0, awayGames = 0;

        foreach (var group in groups)
        {
            foreach (var row in group?.AsArray() ?? [])
            {
                var teamId = row?["team"]?["id"]?.GetValue<int?>();
                var rank = row?["rank"]?.GetValue<int?>();
                if (teamId is null || rank is null) continue;

                var home = ParseVenue(row?["home"]);
                var away = ParseVenue(row?["away"]);
                teams[teamId.Value] = new TeamStanding(rank.Value, home, away);

                homeGoals += home.GoalsFor;
                homeGames += home.Played;
                awayGoals += away.GoalsFor;
                awayGames += away.Played;
            }
        }

        if (teams.Count == 0) return null;

        double? homeAvg = homeGames >= 10 ? (double)homeGoals / homeGames : null;
        double? awayAvg = awayGames >= 10 ? (double)awayGoals / awayGames : null;

        return new LeagueTable(
            teams,
            homeAvg ?? StrengthEstimator.DefaultLeagueHomeGoals,
            awayAvg ?? StrengthEstimator.DefaultLeagueAwayGoals);
    }

    private static VenueRecord ParseVenue(JsonNode? node) => new(
        node?["played"]?.GetValue<int?>() ?? 0,
        node?["goals"]?["for"]?.GetValue<int?>() ?? 0,
        node?["goals"]?["against"]?.GetValue<int?>() ?? 0);

    // ---------------------------------------------------------------------------
    // Skador
    // ---------------------------------------------------------------------------

    private async Task<JsonNode?> GetNextFixtureCachedAsync(int teamId)
    {
        var cacheKey = $"nextfix_{teamId}";
        if (_cache.TryGetValue(cacheKey, out JsonNode? cached))
            return cached;

        try
        {
            var json = await _client.GetNextFixtureAsync(teamId);
            _cache.Set(cacheKey, json, FixtureCacheDuration);
            return json;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kunde inte hämta nästa fixture för lag {TeamId}", teamId);
            return null;
        }
    }

    private async Task<int> GetInjuryCountAsync(int teamId, JsonNode? nextFixtureJson)
    {
        try
        {
            var fixtureId = nextFixtureJson?["response"]?.AsArray()
                ?.FirstOrDefault()?["fixture"]?["id"]?.GetValue<int?>();

            if (!fixtureId.HasValue) return 0;

            var cacheKey = $"injuries_{teamId}_{fixtureId}";
            if (_cache.TryGetValue(cacheKey, out int cachedCount))
                return cachedCount;

            var injuries = await _client.GetInjuriesAsync(teamId, fixtureId.Value);
            var count = injuries?["response"]?.AsArray()?.Count ?? 0;
            _cache.Set(cacheKey, count, FixtureCacheDuration);
            return count;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kunde inte hämta skadelista för lag {TeamId}", teamId);
            return 0;
        }
    }

    // ---------------------------------------------------------------------------
    // Lag-ID
    // ---------------------------------------------------------------------------

    private async Task<int?> GetTeamIdAsync(string teamName)
    {
        var cacheKey = $"teamid_{teamName.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out int cachedId))
            return cachedId;

        var result = await _client.SearchTeamAsync(teamName);
        var teams = result?["response"]?.AsArray();
        if (teams is null || teams.Count == 0) return null;

        var best = teams
            .Select(t => (
                Id: t?["team"]?["id"]?.GetValue<int?>(),
                Name: t?["team"]?["name"]?.GetValue<string>() ?? "",
                National: t?["team"]?["national"]?.GetValue<bool?>() ?? false))
            .Where(t => t.Id.HasValue)
            .OrderByDescending(t => ScoreTeamCandidate(teamName, t.Name, t.National))
            .FirstOrDefault();

        if (best.Id is null) return null;

        if (!best.Name.Equals(teamName, StringComparison.OrdinalIgnoreCase))
            _logger.LogInformation("Lagsökning '{Query}' → '{Match}' (id {Id})", teamName, best.Name, best.Id);

        _cache.Set(cacheKey, best.Id.Value, TeamIdCacheDuration);
        return best.Id;
    }

    // Suffix som betyder dam-, ungdoms- eller reservlag
    private static readonly string[] SecondaryTeamMarkers =
        [" W", " U17", " U18", " U19", " U20", " U21", " U23", " II", " B", " Reserves", " Youth", " Women"];

    /// <summary>
    /// Poängsätter en sökträff. Exakt namn &gt; börjar med &gt; innehåller. Dam-, ungdoms-,
    /// reserv- och landslag straffas eftersom poolspelet nästan alltid gäller A-lag.
    /// </summary>
    public static int ScoreTeamCandidate(string query, string candidate, bool national)
    {
        int score = 0;
        if (candidate.Equals(query, StringComparison.OrdinalIgnoreCase)) score += 100;
        else if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score += 40;
        else if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase)) score += 20;

        if (SecondaryTeamMarkers.Any(m => candidate.EndsWith(m, StringComparison.OrdinalIgnoreCase)))
            score -= 80;
        if (national) score -= 50;

        // Kortare namn = troligen huvudlaget när flera innehåller söksträngen
        score -= Math.Max(0, candidate.Length - query.Length) / 4;
        return score;
    }
}
