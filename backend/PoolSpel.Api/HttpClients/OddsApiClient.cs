using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoolSpel.Api.HttpClients;

/// <summary>
/// The Odds API (the-odds-api.com): odds från många bookmakers, bland annat Betfair-börsen och Pinnacle.
/// Gratisplanen ger 500 krediter i månaden. Ett anrop för en liga med marknaderna h2h och totals
/// i en region kostar 2 krediter. Nyckeln ligger i OddsApi:ApiKey (appsettings.Development.json).
/// </summary>
public class OddsApiClient
{
    public const string BaseUrl = "https://api.the-odds-api.com/v4/";

    /// <summary>Skarpa källor: börserna (marginal ~0–2 %) och Pinnacle (låg marginal).</summary>
    public const string SharpBookmakers = "betfair_ex_eu,pinnacle,matchbook";

    private readonly HttpClient _http;
    private readonly ILogger<OddsApiClient> _logger;
    private readonly string? _apiKey;

    public OddsApiClient(HttpClient http, IConfiguration configuration, ILogger<OddsApiClient> logger)
    {
        _http = http;
        _logger = logger;
        _apiKey = configuration["OddsApi:ApiKey"];
    }

    public bool HasKey => !string.IsNullOrWhiteSpace(_apiKey);

    /// <summary>Krediter kvar enligt /sports, som inte kostar något. Null om saldot inte gick att läsa.</summary>
    public async Task<int?> GetRemainingAsync()
    {
        if (!HasKey) return null;
        try
        {
            using var res = await _http.GetAsync($"sports/?apiKey={Uri.EscapeDataString(_apiKey!)}");
            return Header(res, "x-requests-remaining");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("Saldot hos The Odds API gick inte att läsa: {Message}", ex.GetType().Name);
            return null;
        }
    }

    private static int? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var v) &&
        double.TryParse(v.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? (int)r : null;

    /// <summary>Odds för alla kommande matcher i en liga, krediter kvar denna månad och vad anropet kostade.</summary>
    public async Task<(JsonArray? Events, int? Remaining, int? Cost)> GetOddsAsync(string sportKey)
    {
        if (!HasKey) return (null, null, null);
        var url = $"sports/{Uri.EscapeDataString(sportKey)}/odds?apiKey={Uri.EscapeDataString(_apiKey!)}" +
                  $"&bookmakers={SharpBookmakers}&markets=h2h,totals&oddsFormat=decimal";
        int? remaining = null, cost = null;
        try
        {
            using var res = await _http.GetAsync(url);
            (remaining, cost) = (Header(res, "x-requests-remaining"), Header(res, "x-requests-last"));
            if (!res.IsSuccessStatusCode)
            {
                // Nyckeln får aldrig hamna i loggen – logga bara ligan och statusen
                _logger.LogWarning("The Odds API svarade {Status} för {Sport}", (int)res.StatusCode, sportKey);
                return (null, remaining, cost);
            }
            await using var stream = await res.Content.ReadAsStreamAsync();
            return ((await JsonNode.ParseAsync(stream)) as JsonArray, remaining, cost);
        }
        // Även ett svar som inte är JSON kan ha kostat krediter, så saldo och kostnad skickas med
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            _logger.LogWarning("The Odds API gick inte att läsa för {Sport}: {Message}", sportKey, ex.GetType().Name);
            return (null, remaining, cost);
        }
    }
}
