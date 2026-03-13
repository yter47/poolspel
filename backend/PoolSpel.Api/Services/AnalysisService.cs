using System.Text.Json;
using System.Text.Json.Nodes;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Bygger en strukturerad prompt och anropar Claude API för matchanalys.
/// Parsar Claude:s JSON-svar och beräknar value edge för varje match.
/// </summary>
public class AnalysisService : IAnalysisService
{
    private readonly AnthropicClient _claude;
    private readonly ILogger<AnalysisService> _logger;

    public AnalysisService(AnthropicClient claude, ILogger<AnalysisService> logger)
    {
        _claude = claude;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<List<MatchAnalysis>> AnalyzeDrawAsync(Draw draw, List<MatchStats?> stats)
    {
        var matchDataJson = BuildMatchDataJson(draw, stats);
        var prompt = BuildPrompt(matchDataJson);

        _logger.LogInformation("Skickar {MatchCount} matcher till Claude för analys", draw.Matches.Count);

        var response = await _claude.SendMessageAsync(prompt, maxTokens: 4000);
        return ParseClaudeResponse(response, draw);
    }

    // ---------------------------------------------------------------------------
    // Prompt-byggare
    // ---------------------------------------------------------------------------

    private static string BuildMatchDataJson(Draw draw, List<MatchStats?> stats)
    {
        var statsByIndex = stats.ToList();

        var matchData = draw.Matches.Select((match, i) =>
        {
            var matchStats = i < statsByIndex.Count ? statsByIndex[i] : null;
            var dist = match.Distribution;

            return new
            {
                eventNumber = match.EventNumber,
                homeTeam = match.HomeTeam,
                awayTeam = match.AwayTeam,
                matchStart = match.StartTime.ToString("yyyy-MM-dd HH:mm"),
                publicDistribution = dist is null ? null : new
                {
                    home = dist.Home,
                    draw = dist.Draw,
                    away = dist.Away
                },
                odds = new
                {
                    home = match.Odds.Home,
                    draw = match.Odds.Draw,
                    away = match.Odds.Away
                },
                statistics = matchStats is null ? null : new
                {
                    homeForm = matchStats.HomeForm,
                    awayForm = matchStats.AwayForm,
                    homeXgAvg = matchStats.HomeXgAvg,
                    awayXgAvg = matchStats.AwayXgAvg,
                    headToHead = matchStats.HeadToHead.Take(5).Select(h => new
                    {
                        date = h.Date.ToString("yyyy-MM-dd"),
                        homeTeam = h.HomeTeam,
                        awayTeam = h.AwayTeam,
                        score = $"{h.HomeGoals}-{h.AwayGoals}"
                    })
                }
            };
        });

        return JsonSerializer.Serialize(matchData, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string BuildPrompt(string matchDataJson) => $$"""
        Du är en expert på fotbollsanalys och poolspel (Stryktipset/Europatipset).
        Analysera följande matcher i omgången baserat på tillgänglig statistik.

        För varje match, uppskatta statistiska sannolikheter för 1/X/2 baserat på:
        - Laglagens form (senaste 5 matcher)
        - Head-to-head-historik
        - Expected Goals (xG) om tillgängligt
        - Oddsens implicita sannolikheter (konvertera: p = 1/odds)
        - Publikens fördelning (om folket kraftigt överspelat ett utfall, justera ned)

        Returnera ENDAST ett JSON-objekt utan förklarande text, i exakt detta format:
        {
          "matches": [
            {
              "eventNumber": 1,
              "statisticalProbability": { "home": 0.45, "draw": 0.28, "away": 0.27 },
              "recommendation": "1",
              "confidence": "medium",
              "reasoning": "Kort motivering på svenska (max 2 meningar)"
            }
          ]
        }

        Regler:
        - statisticalProbability ska summera till exakt 1.0
        - recommendation: det utfall med bäst förväntad avkastning givet value
        - confidence: "low" om osäker, "medium" om rimlig grund, "high" om stark indikation
        - Om statistik saknas för en match, basera dig enbart på odds och publik fördelning

        Matcher att analysera:
        {{matchDataJson}}
        """;

    // ---------------------------------------------------------------------------
    // Svar-parsning
    // ---------------------------------------------------------------------------

    private List<MatchAnalysis> ParseClaudeResponse(string response, Draw draw)
    {
        try
        {
            // Claude kan ibland omge JSON med ```json ... ``` – rensa det
            var cleaned = response.Trim();
            if (cleaned.StartsWith("```"))
            {
                cleaned = cleaned[(cleaned.IndexOf('\n') + 1)..];
                cleaned = cleaned[..cleaned.LastIndexOf("```")].Trim();
            }

            var node = JsonNode.Parse(cleaned);
            var matchNodes = node?["matches"]?.AsArray()
                ?? throw new InvalidOperationException("Ingen 'matches'-array i Claude-svar.");

            var result = new List<MatchAnalysis>();

            foreach (var matchNode in matchNodes)
            {
                try
                {
                    var eventNumber = matchNode?["eventNumber"]?.GetValue<int>() ?? 0;
                    var originalMatch = draw.Matches.FirstOrDefault(m => m.EventNumber == eventNumber);

                    if (originalMatch is null)
                    {
                        _logger.LogWarning("Claude returnerade okänt eventNumber: {EventNumber}", eventNumber);
                        continue;
                    }

                    var prob = matchNode?["statisticalProbability"];
                    var statProb = new AnalysisProbability(
                        Home: prob?["home"]?.GetValue<double>() ?? 0,
                        Draw: prob?["draw"]?.GetValue<double>() ?? 0,
                        Away: prob?["away"]?.GetValue<double>() ?? 0
                    );

                    // Konvertera publik fördelning (procent 0-100) till 0-1 skala
                    var dist = originalMatch.Distribution;
                    var publicProb = dist is not null
                        ? new AnalysisProbability(
                            Home: (double)dist.Home / 100.0,
                            Draw: (double)dist.Draw / 100.0,
                            Away: (double)dist.Away / 100.0)
                        : new AnalysisProbability(1.0/3, 1.0/3, 1.0/3);

                    // Value Edge = statistisk sannolikhet - publik fördelning (i procentenheter)
                    var edge = new ValueEdge(
                        Home: Math.Round((statProb.Home - publicProb.Home) * 100, 1),
                        Draw: Math.Round((statProb.Draw - publicProb.Draw) * 100, 1),
                        Away: Math.Round((statProb.Away - publicProb.Away) * 100, 1)
                    );

                    result.Add(new MatchAnalysis(
                        EventNumber: eventNumber,
                        HomeTeam: originalMatch.HomeTeam,
                        AwayTeam: originalMatch.AwayTeam,
                        PublicDistribution: publicProb,
                        StatisticalProbability: statProb,
                        ValueEdge: edge,
                        Recommendation: matchNode?["recommendation"]?.GetValue<string>() ?? "1",
                        Confidence: matchNode?["confidence"]?.GetValue<string>() ?? "low",
                        Reasoning: matchNode?["reasoning"]?.GetValue<string>() ?? ""
                    ));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Kunde inte parsa analysresultat för en match.");
                }
            }

            _logger.LogInformation("Parsade {Count} matchanalyser från Claude", result.Count);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Kunde inte parsa Claude:s svar. Råsvar: {Response}", response[..Math.Min(500, response.Length)]);
            throw new InvalidOperationException("Kunde inte tolka AI-analysen. Försök igen.", ex);
        }
    }
}
