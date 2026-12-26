using Anthropic.Exceptions;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>
/// Bygger sannolikheter per match i fyra steg:
///
///   1. Marknad  – oddsen utan marginal (potensmetoden). Bästa enskilda prediktorn.
///   2. Modell   – Dixon-Coles på xG/mål, normaliserat mot ligasnittet.
///   3. Blandning – logaritmisk pool: p ∝ marknad^wₘ · modell^wₚ (vikter i Model-sektionen).
///   4. Claude   – får justera högst ±MaxClaudeAdjustmentPp procentenheter per utfall,
///                 bara när det finns information modellerna missar. Claude ser INTE
///                 folkets fördelning, så den kan inte räknas in två gånger.
///                 Avstängt som standard (Model:UseClaudeInPool): underlaget innehåller
///                 varken skador eller nyheter, så justeringen blir en gissning.
///
/// Värdet räknas sist: kvot = p / folkets andel.
/// Om Claude saknas eller fallerar fortsätter analysen utan justering.
/// </summary>
public class AnalysisService : IAnalysisService
{
    private readonly ClaudeClient _claude;
    private readonly IPoissonService _poisson;
    private readonly IMemoryCache _cache;
    private readonly ILogger<AnalysisService> _logger;

    private readonly double _marketWeight;
    private readonly double _poissonWeight;
    private readonly double _maxAdjustmentPp;
    private readonly bool _useClaude;

    private static readonly TimeSpan ClaudeCacheDuration = TimeSpan.FromMinutes(30);
    private const double MinProbability = 0.005;

    public AnalysisService(
        ClaudeClient claude, IPoissonService poisson, IMemoryCache cache,
        IConfiguration configuration, ILogger<AnalysisService> logger)
    {
        _claude = claude;
        _poisson = poisson;
        _cache = cache;
        _logger = logger;

        _marketWeight = configuration.GetValue("Model:MarketWeight", 1.0);
        _poissonWeight = configuration.GetValue("Model:PoissonWeight", 0.0);
        _maxAdjustmentPp = configuration.GetValue("Model:MaxClaudeAdjustmentPp", 5.0);
        _useClaude = configuration.GetValue("Model:UseClaude", true) && configuration.GetValue("Model:UseClaudeInPool", false);
    }

    /// <inheritdoc />
    public string ClaudeStatus { get; private set; } = "off";

    /// <inheritdoc />
    public async Task<List<MatchAnalysis>> AnalyzeDrawAsync(Draw draw, List<MatchStats?> stats)
    {
        var bases = draw.Matches
            .Select((match, i) => BuildBase(match, i < stats.Count ? stats[i] : null))
            .ToList();

        var adjustments = await GetClaudeAdjustmentsAsync(draw, bases);

        return bases
            .Select(b => Finalize(b, b.Match.Lottery is null ? adjustments.GetValueOrDefault(b.Match.EventNumber) : null))
            .ToList();
    }

    // ---------------------------------------------------------------------------
    // Steg 1–3: marknad, modell, blandning
    // ---------------------------------------------------------------------------

    private record BaseAnalysis(
        Match Match,
        MatchStats? Stats,
        AnalysisProbability Public,
        AnalysisProbability? Market,
        PoissonResult? Poisson,
        AnalysisProbability Blend,
        double? Overround);

    private BaseAnalysis BuildBase(Match match, MatchStats? stats)
    {
        var odds = match.Odds;
        var market = ProbabilityMath.DevigPower(odds.Home, odds.Draw, odds.Away);
        var overround = ProbabilityMath.Overround(odds.Home, odds.Draw, odds.Away);
        var poisson = _poisson.Calculate(stats?.Strength);
        var publicProb = PublicProbability(match.Distribution);

        var sources = new List<(AnalysisProbability, double)>();
        if (market is not null) sources.Add((market, _marketWeight));
        // Backtestet (PoolSpel.Backtest) gav bästa modellvikt 0 % när det finns odds. Utan odds är modellen
        // ändå bättre än ingenting och får bestämma ensam.
        if (poisson is not null) sources.Add((poisson.Probability, market is null ? 1.0 : _poissonWeight));

        // Utan odds och modell finns ingen egen information – utgå från folket (värde 1.0 överallt)
        var blend = sources.Count > 0 ? ProbabilityMath.LogPool(sources) : publicProb;

        // En struken match lottas, så då säger varken odds eller modell något
        if (match.Lottery is { } lots)
            return new BaseAnalysis(match, null, publicProb, null, null,
                ProbabilityMath.Normalize([(double)lots.Home, (double)lots.Draw, (double)lots.Away]), null);

        return new BaseAnalysis(match, stats, publicProb, market, poisson, blend, overround);
    }

    /// <summary>Folkets fördelning i heltalsprocent → normaliserad 0–1. Saknas den antas 1/3.</summary>
    private static AnalysisProbability PublicProbability(Distribution? dist)
    {
        if (dist is null || dist.Home + dist.Draw + dist.Away <= 0)
            return new AnalysisProbability(1.0 / 3, 1.0 / 3, 1.0 / 3);

        return ProbabilityMath.Normalize([(double)dist.Home, (double)dist.Draw, (double)dist.Away]);
    }

    // ---------------------------------------------------------------------------
    // Steg 4: slutlig sannolikhet och värde
    // ---------------------------------------------------------------------------

    private record ClaudeAdjustment(AnalysisProbability AdjustPp, string Reasoning);

    private MatchAnalysis Finalize(BaseAnalysis b, ClaudeAdjustment? adj)
    {
        var baseArr = ProbabilityMath.ToArray(b.Blend);
        var adjArr = adj is null ? [0.0, 0.0, 0.0] : ProbabilityMath.ToArray(adj.AdjustPp);

        var final = ProbabilityMath.Round(ProbabilityMath.Normalize(
            baseArr.Select((p, i) => Math.Max(MinProbability, p + adjArr[i] / 100.0)).ToArray()));

        var finalArr = ProbabilityMath.ToArray(final);
        var publicArr = ProbabilityMath.ToArray(b.Public);

        var edge = new ValueEdge(
            Home: Math.Round((finalArr[0] - publicArr[0]) * 100, 1),
            Draw: Math.Round((finalArr[1] - publicArr[1]) * 100, 1),
            Away: Math.Round((finalArr[2] - publicArr[2]) * 100, 1));

        var ratioArr = finalArr.Select((p, i) => p / Math.Max(publicArr[i], MinProbability)).ToArray();
        var ratio = new ValueRatio(Math.Round(ratioArr[0], 3), Math.Round(ratioArr[1], 3), Math.Round(ratioArr[2], 3));

        int recIdx = ArgMax(finalArr);
        int valueIdx = Enumerable.Range(0, 3)
            .Where(i => finalArr[i] >= 0.10)
            .OrderByDescending(i => ratioArr[i])
            .DefaultIfEmpty(recIdx)
            .First();

        double top = finalArr[recIdx];
        var confidence = top >= 0.60 ? "high" : top >= 0.45 ? "medium" : "low";

        ModelDetails? model = b.Poisson is null && b.Overround is null
            ? null
            : new ModelDetails(
                LambdaHome: b.Poisson?.LambdaHome ?? 0,
                LambdaAway: b.Poisson?.LambdaAway ?? 0,
                DataSource: b.Stats?.Strength?.DataSource ?? "ingen",
                SampleSize: b.Stats?.Strength?.SampleSize ?? 0,
                Overround: b.Overround is { } o ? Math.Round(o, 4) : null);

        var reasoning = !string.IsNullOrWhiteSpace(adj?.Reasoning)
            ? adj!.Reasoning
            : AutoReasoning(b, final, ratioArr, recIdx, valueIdx);

        return new MatchAnalysis(
            EventNumber: b.Match.EventNumber,
            HomeTeam: b.Match.HomeTeam,
            AwayTeam: b.Match.AwayTeam,
            PublicDistribution: ProbabilityMath.Round(b.Public),
            StatisticalProbability: final,
            MarketProbability: b.Market is null ? null : ProbabilityMath.Round(b.Market),
            PoissonProbability: b.Poisson?.Probability,
            Model: model,
            ClaudeAdjustment: adj?.AdjustPp,
            ValueEdge: edge,
            ValueRatio: ratio,
            Recommendation: ProbabilityMath.Signs[recIdx],
            ValuePick: ProbabilityMath.Signs[valueIdx],
            Confidence: confidence,
            Reasoning: reasoning,
            DrawnByLot: b.Match.Lottery is not null);
    }

    private static string AutoReasoning(BaseAnalysis b, AnalysisProbability final, double[] ratio, int recIdx, int valueIdx)
    {
        var sign = ProbabilityMath.Signs[recIdx];
        var parts = new List<string>();
        if (b.Market is not null)
            parts.Add($"Oddsen ger {sign} {ProbabilityMath.ToArray(b.Market)[recIdx]:P0}");
        if (b.Poisson is not null)
            parts.Add($"modellen {ProbabilityMath.ToArray(b.Poisson.Probability)[recIdx]:P0} (λ {b.Poisson.LambdaHome:0.00}–{b.Poisson.LambdaAway:0.00})");

        var vSign = ProbabilityMath.Signs[valueIdx];
        var text = b.Match.Lottery is not null ? "Matchen är struken och tecknet lottas. Chanserna är lottningens." : parts.Count > 0 ? string.Join(", ", parts) + "." : "Inga odds eller statistik – folkets fördelning används.";
        return $"{text} Bäst värde: {vSign} (kvot {ratio[valueIdx]:0.00}, folket {ProbabilityMath.ToArray(b.Public)[valueIdx]:P0}).";
    }

    private static int ArgMax(double[] a) => a[0] >= a[1] && a[0] >= a[2] ? 0 : a[1] >= a[2] ? 1 : 2;

    // ---------------------------------------------------------------------------
    // Claude
    // ---------------------------------------------------------------------------

    private async Task<Dictionary<int, ClaudeAdjustment>> GetClaudeAdjustmentsAsync(Draw draw, List<BaseAnalysis> bases)
    {
        if (!_useClaude || !_claude.IsConfigured || bases.Count == 0)
        {
            ClaudeStatus = "off";
            return [];
        }

        int withStats = bases.Count(b => b.Stats is not null);
        var cacheKey = $"claude_adj_{draw.Game}_{draw.DrawNumber}_{withStats}";
        if (_cache.TryGetValue(cacheKey, out Dictionary<int, ClaudeAdjustment>? cached) && cached is not null)
        {
            ClaudeStatus = "ok";
            return cached;
        }

        try
        {
            var json = await _claude.GetStructuredJsonAsync(SystemPrompt, BuildPrompt(bases), AdjustmentSchema);
            if (json is null)
            {
                ClaudeStatus = "refused";
                return [];
            }

            var result = ParseAdjustments(json, bases.Select(b => b.Match.EventNumber).ToHashSet());
            _cache.Set(cacheKey, result, ClaudeCacheDuration);
            ClaudeStatus = "ok";
            _logger.LogInformation("Claude justerade {Count} av {Total} matcher", result.Count(r => HasAdjustment(r.Value)), bases.Count);
            return result;
        }
        catch (Exception ex)
        {
            ClaudeStatus = ClassifyClaudeError(ex);
            _logger.LogWarning(ex, "Claude-justering misslyckades ({Status}) – fortsätter utan", ClaudeStatus);
            return [];
        }
    }

    /// <summary>
    /// Slut på krediter ger enligt API-dokumentationen meddelandet "Your credit balance is too low…";
    /// en egen utgiftsgräns ger en 400 och Anthropics månadstak en 429 med egen felkod.
    /// Prompten är fast och fungerar annars, så en 400 här handlar i praktiken om saldo eller gräns.
    /// </summary>
    public static string ClassifyClaudeError(Exception ex) => ex switch
    {
        Anthropic.Models.AnthropicEnforcedSpendLimitReachedException => "no-credits",
        AnthropicUnauthorizedException or AnthropicForbiddenException => "auth",
        AnthropicApiException e when (int)e.StatusCode == 402 => "no-credits",
        AnthropicBadRequestException e when
            e.Message.Contains("credit", StringComparison.OrdinalIgnoreCase) ||
            e.Message.Contains("limit", StringComparison.OrdinalIgnoreCase) => "no-credits",
        _ => "error",
    };

    private static bool HasAdjustment(ClaudeAdjustment a) =>
        Math.Abs(a.AdjustPp.Home) + Math.Abs(a.AdjustPp.Draw) + Math.Abs(a.AdjustPp.Away) > 0.01;

    private Dictionary<int, ClaudeAdjustment> ParseAdjustments(string json, HashSet<int> validEvents)
    {
        var result = new Dictionary<int, ClaudeAdjustment>();
        using var doc = JsonDocument.Parse(json);

        foreach (var m in doc.RootElement.GetProperty("matches").EnumerateArray())
        {
            int ev = m.GetProperty("eventNumber").GetInt32();
            if (!validEvents.Contains(ev)) continue;

            double[] raw =
            [
                m.GetProperty("adjustHome").GetDouble(),
                m.GetProperty("adjustDraw").GetDouble(),
                m.GetProperty("adjustAway").GetDouble(),
            ];
            result[ev] = new ClaudeAdjustment(CleanAdjustment(raw, _maxAdjustmentPp),
                m.GetProperty("reasoning").GetString() ?? "");
        }
        return result;
    }

    /// <summary>Centrerar justeringen till summa 0 och skalar ned den så att inget utfall flyttas mer än ±max.
    /// Kapas utfallen var för sig blir summan inte 0, och normaliseringen efteråt flyttar dem förbi taket.</summary>
    public static AnalysisProbability CleanAdjustment(double[] raw, double maxPp)
    {
        var finite = raw.Select(v => double.IsFinite(v) ? v : 0).ToArray();
        double mean = finite.Average();
        double largest = finite.Max(v => Math.Abs(v - mean));
        double scale = largest > maxPp ? maxPp / largest : 1;
        var centered = finite.Select(v => (v - mean) * scale).ToArray();
        return new AnalysisProbability(Math.Round(centered[0], 2), Math.Round(centered[1], 2), Math.Round(centered[2], 2));
    }

    private string SystemPrompt => $"""
        Du är en erfaren fotbollsanalytiker som hjälper till med poolspel (Stryktipset/Europatipset).
        För varje match får du två färdiga sannolikhetsbedömningar:
        - market: spelbolagens odds med marginalen borttagen. Oddsmarknaden är i regel mycket effektiv.
        - model: en Dixon-Coles-modell byggd på xG/mål och ligasnitt (λ = förväntade mål).
        Din uppgift är att föreslå små justeringar (procentenheter, högst ±{_maxAdjustmentPp:0} per utfall)
        bara när underlaget tydligt pekar på något som båda bedömningarna sannolikt missar,
        t.ex. många skador, tydlig formsvacka eller formtopp, eller stark motivationsskillnad i tabellen.
        Sätt 0 på alla tre när du inte har en konkret anledning – det är det vanligaste korrekta svaret.
        Hitta inte på nyheter, skador eller avstängningar som inte finns i underlaget.
        """;

    private string BuildPrompt(List<BaseAnalysis> bases)
    {
        var matches = bases.Select(b => new
        {
            eventNumber = b.Match.EventNumber,
            match = $"{b.Match.HomeTeam} – {b.Match.AwayTeam}",
            start = b.Match.StartTime.ToString("yyyy-MM-dd HH:mm"),
            market = b.Market is null ? null : Pct(b.Market),
            model = b.Poisson is null ? null : new
            {
                probability = Pct(b.Poisson.Probability),
                lambdaHome = b.Poisson.LambdaHome,
                lambdaAway = b.Poisson.LambdaAway,
                dataSource = b.Stats?.Strength?.DataSource,
            },
            combined = Pct(b.Blend),
            statistics = b.Stats is null ? null : new
            {
                homeForm = b.Stats.HomeForm,
                homeFormAtHome = b.Stats.HomeFormHome,
                awayForm = b.Stats.AwayForm,
                awayFormAway = b.Stats.AwayFormAway,
                homeXg = b.Stats.HomeXgAvg > 0 ? new { forAvg = b.Stats.HomeXgAvg, againstAvg = b.Stats.HomeXgAgainst } : null,
                awayXg = b.Stats.AwayXgAvg > 0 ? new { forAvg = b.Stats.AwayXgAvg, againstAvg = b.Stats.AwayXgAgainst } : null,
                homeLeaguePos = b.Stats.HomeLeaguePosition,
                awayLeaguePos = b.Stats.AwayLeaguePosition,
                homeInjuries = b.Stats.HomeInjuries,
                awayInjuries = b.Stats.AwayInjuries,
                headToHead = b.Stats.HeadToHead.Take(5).Select(h => $"{h.Date:yyyy-MM-dd} {h.HomeTeam} {h.HomeGoals}-{h.AwayGoals} {h.AwayTeam}"),
            },
        });

        var json = JsonSerializer.Serialize(matches, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });

        return $"""
            Matcher (sannolikheter i procent, ordning 1/X/2):
            {json}

            För varje match, returnera adjustHome, adjustDraw och adjustAway i procentenheter.
            De tre ska summera till 0 och vart och ett ligga mellan -{_maxAdjustmentPp:0} och {_maxAdjustmentPp:0}.
            reasoning: högst två meningar på svenska om vad som avgör matchen och varför du justerade
            (eller varför du inte gjorde det). Ta med alla matcher.
            """;
    }

    private static object Pct(AnalysisProbability p) => new
    {
        home = Math.Round(p.Home * 100, 1),
        draw = Math.Round(p.Draw * 100, 1),
        away = Math.Round(p.Away * 100, 1),
    };

    private static readonly Dictionary<string, JsonElement> AdjustmentSchema = new()
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new
        {
            matches = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        eventNumber = new { type = "integer" },
                        adjustHome = new { type = "number" },
                        adjustDraw = new { type = "number" },
                        adjustAway = new { type = "number" },
                        reasoning = new { type = "string" },
                    },
                    required = new[] { "eventNumber", "adjustHome", "adjustDraw", "adjustAway", "reasoning" },
                    additionalProperties = false,
                },
            },
        }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "matches" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };
}
