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
        _model = configuration["Anthropic:Model"] is { Length: > 0 } m ? m : "claude-opus-5-6";
        PickModel = configuration["Anthropic:PickModel"] is { Length: > 0 } pick ? pick : "claude-sonnet-5-6";
        ExtractModel = configuration["Anthropic:ExtractModel"] is { Length: > 0 } extract ? extract : "claude-haiku-5-5";

        var apiKey = configuration["Anthropic:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

        if (!string.IsNullOrWhiteSpace(apiKey))
            _client = new AnthropicClient { ApiKey = apiKey, Timeout = TimeSpan.FromMinutes(3) };
    }

    public bool IsConfigured => _client is not null;

    /// <summary>Modellen för nyhetskollen, där ett missat besked kostar mer än själva anropet.</summary>
    public string Model => _model;

    /// <summary>Väljer och motiverar spel på Oddset. Reglerna är fasta och chanserna låsta, så en billigare modell räcker.</summary>
    public string PickModel { get; }

    /// <summary>Gör om färdiga anteckningar till JSON.</summary>
    public string ExtractModel { get; }

    /// <summary>Fritextsvar från en webbsökning, med förbrukning för kostnadsberäkning.</summary>
    public sealed record ResearchResult(string Text, int Searches, long InputTokens, long OutputTokens, string Model);

    /// <summary>
    /// Låter Claude söka på webben (högst <paramref name="maxSearches"/> sökningar) och svara i fritext.
    /// Strukturerad output går inte att kombinera med webbsökningens källhänvisningar, så svaret
    /// görs om till JSON i ett separat anrop. Returnerar null om modellen avböjer.
    /// </summary>
    public async Task<ResearchResult?> ResearchAsync(
        string system, string prompt, int maxSearches, CancellationToken cancellationToken = default)
    {
        if (_client is null)
            throw new InvalidOperationException("Claude är inte konfigurerad (saknar API-nyckel).");

        _logger.LogInformation("Nyhetskoll med webbsökning via Claude ({Model}), högst {Max} sökningar", _model, maxSearches);

        List<BetaMessageParam> messages = [new BetaUserMessageParam { Content = prompt }];
        var text = new System.Text.StringBuilder();
        int searches = 0;
        long input = 0, output = 0;
        string? container = null;
        string model = _model;

        // pause_turn = serverns sökloop nådde sin gräns; skicka tillbaka svaret oförändrat för att fortsätta
        for (int round = 0; round < 4; round++)
        {
            var response = await _client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = _model,
                MaxTokens = 8000,
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
                System = system,
                OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
                Tools = [new BetaToolUnion(new BetaWebSearchTool20260318 { MaxUses = Math.Max(1, maxSearches - searches) })],
                Container = container,
                Messages = messages,
            }, cancellationToken);

            model = response.Model;
            input += response.Usage.InputTokens + (response.Usage.CacheCreationInputTokens ?? 0)
                     + (response.Usage.CacheReadInputTokens ?? 0);
            output += response.Usage.OutputTokens;
            searches += (int)(response.Usage.ServerToolUse?.WebSearchRequests ?? 0);
            if (response.Container is { } live) container = live.ID;

            if (response.StopReason == "refusal")
            {
                _logger.LogWarning("Claude avböjde nyhetskollen (kategori: {Category})", response.StopDetails?.Category);
                return null;
            }

            foreach (var t in response.Content.Select(b => b.Value).OfType<BetaTextBlock>())
                text.Append(t.Text);

            if (response.StopReason == "max_tokens")
                _logger.LogWarning("Nyhetskollens svar blev avklippt. Spel som saknas visas som ej kollade");
            if (response.StopReason != "pause_turn") break;
            messages.Add(new BetaAssistantMessageParam
            {
                Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList(),
            });
        }

        _logger.LogInformation("Nyhetskoll klar: {Searches} sökningar, {In} in-tokens, {Out} ut-tokens", searches, input, output);
        return new ResearchResult(text.ToString(), searches, input, output, model);
    }

    /// <summary>
    /// Skickar en prompt och returnerar JSON-texten som följer <paramref name="schema"/>.
    /// Returnerar null om modellen avböjer (även efter fallback).
    /// </summary>
    public async Task<string?> GetStructuredJsonAsync(
        string system, string prompt, Dictionary<string, JsonElement> schema, string? model = null,
        CancellationToken cancellationToken = default)
        => (await GetStructuredJsonWithUsageAsync(system, prompt, schema, model, cancellationToken)).Json;

    /// <summary>Som <see cref="GetStructuredJsonAsync"/>, men med förbrukade tokens.</summary>
    public async Task<(string? Json, long InputTokens, long OutputTokens)> GetStructuredJsonWithUsageAsync(
        string system, string prompt, Dictionary<string, JsonElement> schema, string? model = null,
        CancellationToken cancellationToken = default)
    {
        if (_client is null)
            throw new InvalidOperationException("Claude är inte konfigurerad (saknar API-nyckel).");

        model ??= _model;
        _logger.LogInformation("Skickar prompt till Claude ({Model}), längd: {Length} tecken", model, prompt.Length);

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = model,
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

        long inTokens = response.Usage.InputTokens + (response.Usage.CacheCreationInputTokens ?? 0)
                        + (response.Usage.CacheReadInputTokens ?? 0);
        if (response.StopReason == "refusal")
        {
            _logger.LogWarning("Claude avböjde förfrågan (kategori: {Category})", response.StopDetails?.Category);
            return (null, inTokens, response.Usage.OutputTokens);
        }

        if (response.StopReason == "max_tokens")
            throw new InvalidOperationException("Claudes svar blev avklippt, så JSON-texten är ofullständig.");

        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        _logger.LogDebug("Claude ({Model}) svarade med {Length} tecken", response.Model, text.Length);
        return (text, inTokens, response.Usage.OutputTokens);
    }
}
