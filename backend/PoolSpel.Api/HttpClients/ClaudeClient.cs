using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace PoolSpel.Api.HttpClients;

/// <summary>
/// Tunn wrapper runt Anthropics officiella C#-SDK.
///
/// - Strukturerad output (JSON-schema) → svaret är garanterat giltig JSON enligt schemat.
/// - Server-side fallback ("default") → om modellen avböjer av policyskäl körs
///   förfrågan om på en rekommenderad reservmodell inom samma anrop.
/// - Saknas API-nyckel är klienten "inte konfigurerad" och analysen körs utan Claude.
///
/// Nyckel: Anthropic:ApiKey i appsettings, annars miljövariabeln ANTHROPIC_API_KEY.
/// </summary>
public class ClaudeClient
{
    private readonly AnthropicClient? _client;
    private readonly ILogger<ClaudeClient> _logger;
    private readonly string _model;

    public ClaudeClient(IConfiguration configuration, ILogger<ClaudeClient> logger)
    {
        _logger = logger;
        _model = configuration["Anthropic:Model"] is { Length: > 0 } m ? m : "claude-opus-5-5";

        var apiKey = configuration["Anthropic:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

        if (!string.IsNullOrWhiteSpace(apiKey))
            _client = new AnthropicClient { ApiKey = apiKey, Timeout = TimeSpan.FromMinutes(3) };
    }

    public bool IsConfigured => _client is not null;

    public string Model => _model;

    /// <summary>
    /// Skickar en prompt och returnerar JSON-texten som följer <paramref name="schema"/>.
    /// Returnerar null om modellen avböjer (även efter fallback).
    /// </summary>
    public async Task<string?> GetStructuredJsonAsync(
        string system, string prompt, Dictionary<string, JsonElement> schema, CancellationToken cancellationToken = default)
    {
        if (_client is null)
            throw new InvalidOperationException("Claude är inte konfigurerad (saknar API-nyckel).");

        _logger.LogInformation("Skickar prompt till Claude ({Model}), längd: {Length} tecken", _model, prompt.Length);

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = _model,
            MaxTokens = 16000,
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default(),
            System = system,
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.Medium,
                Format = new BetaJsonOutputFormat { Schema = schema },
            },
            Messages = [new BetaUserMessageParam { Content = prompt }],
        }, cancellationToken);

        if (response.StopReason == "refusal")
        {
            _logger.LogWarning("Claude avböjde förfrågan (kategori: {Category})", response.StopDetails?.Category);
            return null;
        }

        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        _logger.LogDebug("Claude ({Model}) svarade med {Length} tecken", response.Model, text.Length);
        return text;
    }
}
