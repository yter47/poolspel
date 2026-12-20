namespace PoolSpel.Api.HttpClients;

/// <summary>
/// Hämtar CSV-filer från football-data.co.uk (gratis, ingen nyckel).
///
///   Huvudligor: mmz4281/{säsong}/{kod}.csv, t.ex. mmz4281/2627/E0.csv – en fil per säsong
///               med resultat, xG, skott, skott på mål, hörnor, kort och odds.
///   Övriga:     new/{land}.csv, t.ex. new/SWE.csv – alla säsonger i en fil, bara resultat.
///
/// Filerna uppdateras ungefär två gånger i veckan.
/// </summary>
public class FootballDataClient
{
    public const string BaseUrl = "https://www.football-data.co.uk/";

    private readonly HttpClient _http;
    private readonly ILogger<FootballDataClient> _logger;

    public FootballDataClient(HttpClient http, ILogger<FootballDataClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>Returnerar filens innehåll, eller null om filen inte finns eller inte gick att hämta.</summary>
    public async Task<string?> GetCsvAsync(string relativePath)
    {
        try
        {
            using var response = await _http.GetAsync(relativePath);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode != 404)
                    _logger.LogWarning("football-data.co.uk svarade {Status} för {Path}", (int)response.StatusCode, relativePath);
                return null;
            }
            var text = await response.Content.ReadAsStringAsync();
            // En saknad fil kan ge en HTML-sida i stället för 404
            return text.TrimStart('\uFEFF').StartsWith('<') ? null : text;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Kunde inte hämta {Path} från football-data.co.uk", relativePath);
            return null;
        }
    }
}
