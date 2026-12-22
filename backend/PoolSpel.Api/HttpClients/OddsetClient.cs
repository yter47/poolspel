using System.Text.Json.Nodes;

namespace PoolSpel.Api.HttpClients;

/// <summary>
/// Svenska Spels Oddset-odds. Oddset drivs av Kambi, och erbjudandet ligger öppet på
/// Kambis CDN under operatören "svenskaspel" – samma odds som på svenskaspel.se.
/// Ingen autentisering. Odds och linjer anges i tusendelar (1930 = 1,93; 2500 = 2,5 mål).
///
///   group.json                       – hela trädet av sporter/länder/ligor
///   listView/football/{path}.json    – kommande matcher i en liga med 1X2
///   betoffer/event/{id}.json         – alla spel (~800) för en match
/// </summary>
public class OddsetClient
{
    public const string BaseUrl = "https://eu-offering-api.kambicdn.com/offering/v2018/svenskaspel/";
    private const string Query = "lang=sv_SE&market=SE";

    private readonly HttpClient _http;
    private readonly ILogger<OddsetClient> _logger;

    public OddsetClient(HttpClient http, ILogger<OddsetClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public Task<JsonNode?> GetGroupTreeAsync() => GetAsync($"group.json?{Query}");

    /// <summary><paramref name="path"/> = t.ex. "england/premier_league" eller "champions_league".</summary>
    public Task<JsonNode?> GetLeagueEventsAsync(string path) =>
        GetAsync($"listView/football/{path}/all/matches.json?{Query}&useCombined=true");

    public Task<JsonNode?> GetEventOffersAsync(long eventId) =>
        GetAsync($"betoffer/event/{eventId}.json?{Query}&includeParticipants=true");

    /// <summary>Alla spel för flera matcher hos ett annat bolag på samma plattform (samma id:n som hos Oddset).</summary>
    public Task<JsonNode?> GetOffersAsync(string operatorKey, IEnumerable<long> eventIds) =>
        GetAsync($"../{operatorKey}/betoffer/event/{string.Join(',', eventIds)}.json?{Query}&includeParticipants=true");

    private async Task<JsonNode?> GetAsync(string url)
    {
        using var res = await _http.GetAsync(url);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode)
        {
            _logger.LogWarning("Oddset svarade {Status} för {Url}", (int)res.StatusCode, url);
            throw new HttpRequestException($"Oddset svarade {(int)res.StatusCode}.");
        }
        await using var stream = await res.Content.ReadAsStreamAsync();
        return await JsonNode.ParseAsync(stream);
    }
}
