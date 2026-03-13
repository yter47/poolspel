using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoolSpel.Api.HttpClients;

/// <summary>
/// Typed HttpClient mot Anthropic Claude API.
/// POST https://api.anthropic.com/v1/messages
/// Kräver: x-api-key header, anthropic-version header.
/// </summary>
public class AnthropicClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<AnthropicClient> _logger;
    private readonly string _model;

    public AnthropicClient(HttpClient httpClient, ILogger<AnthropicClient> logger, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _logger = logger;
        _model = configuration["Anthropic:Model"] ?? "claude-opus-4-5";
    }

    /// <summary>
    /// Skickar ett meddelande till Claude och returnerar svaret som sträng.
    /// </summary>
    /// <param name="prompt">Prompten som skickas till Claude.</param>
    /// <param name="maxTokens">Max antal tokens i svaret.</param>
    public async Task<string> SendMessageAsync(string prompt, int maxTokens = 2000)
    {
        _logger.LogInformation("Skickar prompt till Claude ({Model}), längd: {Length} tecken", _model, prompt.Length);

        var requestBody = new
        {
            model = _model,
            max_tokens = maxTokens,
            messages = new[]
            {
                new { role = "user", content = prompt }
            }
        };

        var json = JsonSerializer.Serialize(requestBody);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await _httpClient.PostAsync("v1/messages", content);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            _logger.LogError("Claude API fel {Status}: {Error}", response.StatusCode, error);
            throw new HttpRequestException($"Claude API returnerade {response.StatusCode}: {error}");
        }

        var responseBody = await response.Content.ReadAsStringAsync();
        var node = JsonNode.Parse(responseBody);

        // Extrahera textsvaret från Anthropic-formatet: content[0].text
        var text = node?["content"]?[0]?["text"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Oväntat svar från Claude API – ingen text hittades.");

        _logger.LogDebug("Claude svarade med {Length} tecken", text.Length);
        return text;
    }
}
