using System.Text.Json.Nodes;

namespace PoolSpel.Api.HttpClients;

/// <summary>
/// Typed HttpClient mot API-Football (v3.football.api-sports.io).
/// Kräver API-nyckel i appsettings: ApiFootball:ApiKey.
/// Gratisplanen tillåter 100 anrop/dag – cacha aggressivt.
/// </summary>
public class ApiFootballClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<ApiFootballClient> _logger;

    public ApiFootballClient(HttpClient httpClient, ILogger<ApiFootballClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Hämtar de senaste N fixturerna för ett givet lag-ID.
    /// </summary>
    public async Task<JsonNode?> GetLastFixturesAsync(int teamId, int count = 5)
    {
        _logger.LogDebug("Hämtar senaste {Count} matcher för lag-ID {TeamId}", count, teamId);
        var response = await _httpClient.GetAsync($"fixtures?team={teamId}&last={count}&status=FT");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Hämtar matchstatistik för en avslutad fixture. Här (och bara här) finns xG,
    /// som statistiktypen "expected_goals" per lag – och bara för ligor där API-Football
    /// har xG-täckning. Fixture-listan (/fixtures) innehåller inte xG.
    /// OBS: 1 anrop per fixture – resultatet ändras aldrig, så cacha länge.
    /// </summary>
    public async Task<JsonNode?> GetFixtureStatisticsAsync(int fixtureId)
    {
        _logger.LogDebug("Hämtar matchstatistik för fixture {FixtureId}", fixtureId);
        var response = await _httpClient.GetAsync($"fixtures/statistics?fixture={fixtureId}");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Söker efter ett lag via namn och returnerar matchande lag-IDs.
    /// </summary>
    public async Task<JsonNode?> SearchTeamAsync(string teamName)
    {
        _logger.LogDebug("Söker efter lag: {TeamName}", teamName);
        var encoded = Uri.EscapeDataString(teamName);
        var response = await _httpClient.GetAsync($"teams?search={encoded}");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Hämtar head-to-head-historik mellan två lag.
    /// </summary>
    public async Task<JsonNode?> GetHeadToHeadAsync(int teamId1, int teamId2, int count = 5)
    {
        _logger.LogDebug("Hämtar H2H för lag {T1} vs {T2}", teamId1, teamId2);
        var response = await _httpClient.GetAsync($"fixtures/headtohead?h2h={teamId1}-{teamId2}&last={count}&status=FT");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Hämtar tabellställning för en liga och säsong.
    /// Svarar med rankad lista per lag-ID.
    /// OBS: 1 anrop per liga – cachelagras per omgång.
    /// </summary>
    public async Task<JsonNode?> GetStandingsAsync(int leagueId, int season)
    {
        _logger.LogDebug("Hämtar tabell för liga {LeagueId}, säsong {Season}", leagueId, season);
        var response = await _httpClient.GetAsync($"standings?league={leagueId}&season={season}");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Hämtar nästa inplanerade fixture för ett lag (ej avslutad).
    /// Används för att få fixture-ID inför skade-hämtning.
    /// OBS: 1 anrop per lag – cachelagras 60 min.
    /// </summary>
    public async Task<JsonNode?> GetNextFixtureAsync(int teamId)
    {
        _logger.LogDebug("Hämtar nästa fixture för lag-ID {TeamId}", teamId);
        var response = await _httpClient.GetAsync($"fixtures?team={teamId}&next=1");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Hämtar skadelistan för ett lag i en specifik fixture.
    /// OBS: 1 anrop per lag – kräver fixture-ID från GetNextFixtureAsync.
    /// </summary>
    public async Task<JsonNode?> GetInjuriesAsync(int teamId, int fixtureId)
    {
        _logger.LogDebug("Hämtar skadelista för lag {TeamId}, fixture {FixtureId}", teamId, fixtureId);
        var response = await _httpClient.GetAsync($"injuries?team={teamId}&fixture={fixtureId}");
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }
}
