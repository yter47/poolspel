using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoolSpel.Api.HttpClients;

/// <summary>
/// Typed HttpClient för kommunikation mot Svenska Spels öppna API.
/// Ingen autentisering krävs.
///
/// Bas-URL: https://api.spela.svenskaspel.se/draw/1/
/// Sökväg:  {game}/draws   (ex. "stryktipset/draws")
/// </summary>
public class SvenskaSpelClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<SvenskaSpelClient> _logger;

    // Giltiga spelnamn mappade till API-sökvägar
    // Bas-URL innehåller redan "/draw/1/" – här anges bara {game}/draws
    private static readonly Dictionary<string, string> DrawPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        { "stryktipset",  "stryktipset/draws"  },
        { "europatipset", "europatipset/draws" }
    };

    public SvenskaSpelClient(HttpClient httpClient, ILogger<SvenskaSpelClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Hämtar rådata (JSON) för tillgängliga omgångar för ett givet spel.
    /// </summary>
    /// <param name="game">Spelets namn: "stryktipset" eller "europatipset"</param>
    public async Task<JsonNode?> GetDrawsJsonAsync(string game)
    {
        if (!DrawPaths.TryGetValue(game, out var path))
            throw new ArgumentException($"Okänt spel: {game}. Tillåtna värden: stryktipset, europatipset.", nameof(game));

        _logger.LogInformation("Hämtar omgångar från Svenska Spels API för spel: {Game}", game);

        var response = await _httpClient.GetAsync(path);
        response.EnsureSuccessStatusCode();

        var content = await response.Content.ReadAsStringAsync();
        return JsonNode.Parse(content);
    }

    /// <summary>
    /// Hämtar rådata (JSON) för en specifik omgång via drawNumber.
    /// Returnerar null om omgången inte finns (404).
    /// </summary>
    public async Task<JsonNode?> GetDrawByNumberJsonAsync(string game, string drawNumber)
    {
        if (!DrawPaths.TryGetValue(game, out var basePath))
            throw new ArgumentException($"Okänt spel: {game}.", nameof(game));

        var path = $"{basePath}/{drawNumber}";
        _logger.LogInformation("Hämtar omgång {DrawNumber} från Svenska Spels API för spel: {Game}", drawNumber, game);

        var response = await _httpClient.GetAsync(path);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        var content = await response.Content.ReadAsStringAsync();
        return JsonNode.Parse(content);
    }
}
