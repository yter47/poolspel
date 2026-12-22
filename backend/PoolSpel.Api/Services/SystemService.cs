using System.Numerics;
using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>
/// Exakt optimering av fulla system (M-system) med dynamisk programmering.
///
/// Varje match har 7 möjliga val: 1, X, 2, 1X, 12, X2, 1X2. För ett fullt system gäller
///   P(13 rätt)          = Πᵢ Σ_{o∈Sᵢ} pₒ
///   förväntat värde     ∝ Πᵢ Σ_{o∈Sᵢ} pₒ / sₒ    (utdelning ≈ omvänt mot folkets andelar)
///   antal rader         = Πᵢ |Sᵢ|
/// Alla tre faktoriserar per match, så målfunktionen
///   Σᵢ [ α · ln Σ pₒ  +  (1 − α) · ln Σ pₒ/sₒ ]
/// kan maximeras exakt med DP över matcherna, där tillståndet är antal rader (alltid 2ᵃ·3ᵇ).
///
/// α (risk) = 1 → högsta chansen till 13 rätt, α → 0 → mest värde (skrällar).
/// Med risk = null provas flera α och den med högst simulerad förväntad återbetalning väljs.
/// </summary>
public class SystemService : ISystemService
{
    private const double DefaultRisk = 0.7;
    private static readonly double[] AutoRiskCandidates = [0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0];
    private const int AutoSimulations = 20000;
    private const int FinalSimulations = 20000;
    private const double MinShare = 0.005;

    private readonly ISystemEvaluator _evaluator;
    private readonly ILogger<SystemService> _logger;

    public SystemService(ISystemEvaluator evaluator, ILogger<SystemService> logger)
    {
        _evaluator = evaluator;
        _logger = logger;
    }

    public SystemSuggestion OptimizeSystem(
        List<MatchAnalysis> analyses, int maxRows, List<MatchOverride>? overrides = null,
        double? risk = null, PoolContext? pool = null)
    {
        var ordered = analyses.OrderBy(a => a.EventNumber).ToList();
        var inputs = ordered.Select(ToInput).ToList();

        var overrideDict = (overrides ?? [])
            .Where(o => o.Outcomes.Count > 0)
            .GroupBy(o => o.EventNumber)
            .ToDictionary(g => g.Key, g => ToMask(g.Last().Outcomes));
        var forced = ordered.Select(a => overrideDict.TryGetValue(a.EventNumber, out var m) ? (int?)m : null).ToArray();

        // Manuella val kan själva överskrida budgeten – då blir budgeten deras produkt
        long forcedRows = forced.Where(f => f.HasValue).Aggregate(1L, (acc, f) => acc * BitOperations.PopCount((uint)f!.Value));
        int budget = (int)Math.Max(maxRows, Math.Min(forcedRows, int.MaxValue));
        if (forcedRows > maxRows)
            _logger.LogWarning("Manuella val kräver {Rows} rader, mer än budgeten {Max}", forcedRows, maxRows);

        bool auto = risk is null && pool is not null;
        double alpha = Math.Clamp(risk ?? DefaultRisk, 0.0, 1.0);
        int[] masks;

        if (auto)
        {
            (alpha, masks) = AutoRisk(inputs, forced, budget, pool!);
        }
        else
        {
            masks = Solve(inputs, forced, budget, alpha);
        }

        var metrics = _evaluator.Evaluate(inputs, masks, pool, FinalSimulations);
        int totalRows = (int)masks.Aggregate(1L, (acc, m) => acc * BitOperations.PopCount((uint)m));

        var selections = ordered.Select((a, i) =>
        {
            var outcomes = FromMask(masks[i]);
            return new MatchSelection(
                EventNumber: a.EventNumber,
                HomeTeam: a.HomeTeam,
                AwayTeam: a.AwayTeam,
                SelectedOutcomes: outcomes,
                IsGardered: outcomes.Count > 1,
                IsLocked: forced[i].HasValue && outcomes.Count == 1,
                CoverageProbability: Math.Round(SystemEvaluator.Covered(inputs[i].P, masks[i]), 4),
                ValueIndex: Math.Round(ValueIndex(inputs[i], masks[i]), 3));
        }).ToList();

        _logger.LogInformation(
            "System: {Rows} rader, α={Alpha} ({Mode}), P(13)={P13:P3}, EV={Ev}",
            totalRows, alpha, auto ? "auto" : "manuell", metrics.P13, metrics.ExpectedReturnSek);

        var cost = (decimal)(totalRows * (pool?.RowPrice ?? 1.0));
        var summary = BuildSummary(selections, totalRows, overrideDict.Count, metrics);
        return new SystemSuggestion(selections, totalRows, cost, metrics, alpha, auto, summary);
    }

    // -------------------------------------------------------------------------
    // Optimering
    // -------------------------------------------------------------------------

    private (double Alpha, int[] Masks) AutoRisk(List<MatchInput> inputs, int?[] forced, int budget, PoolContext pool)
    {
        double bestAlpha = DefaultRisk;
        int[]? bestMasks = null;
        double bestEv = double.NegativeInfinity;
        var seen = new HashSet<string>();

        foreach (var alpha in AutoRiskCandidates)
        {
            var masks = Solve(inputs, forced, budget, alpha);
            if (!seen.Add(string.Join(",", masks))) continue;   // samma system som en tidigare α

            var ev = _evaluator.Evaluate(inputs, masks, pool, AutoSimulations).ExpectedReturnSek ?? 0;
            if (ev > bestEv + 1e-9)
            {
                bestEv = ev;
                bestAlpha = alpha;
                bestMasks = masks;
            }
        }

        return (bestAlpha, bestMasks ?? Solve(inputs, forced, budget, DefaultRisk));
    }

    /// <summary>
    /// DP över matcherna. Tillstånd = antal rader hittills, värde = bästa summan av
    /// per-match-poäng. Returnerar en mask per match (1 = "1", 2 = "X", 4 = "2").
    /// </summary>
    public static int[] Solve(IReadOnlyList<MatchInput> inputs, IReadOnlyList<int?> forced, int maxRows, double alpha)
    {
        int n = inputs.Count;
        var states = new Dictionary<long, (double Score, int[] Masks)> { [1] = (0, []) };

        for (int i = 0; i < n; i++)
        {
            IEnumerable<int> options = forced[i] is int f ? [f] : Enumerable.Range(1, 7);
            var scored = options.Select(m => (Mask: m, Size: BitOperations.PopCount((uint)m), Score: MatchScore(inputs[i], m, alpha))).ToList();

            var next = new Dictionary<long, (double Score, int[] Masks)>();
            foreach (var (rows, state) in states)
            {
                foreach (var (mask, size, score) in scored)
                {
                    long r = rows * size;
                    if (r > maxRows) continue;

                    double total = state.Score + score;
                    if (next.TryGetValue(r, out var cur) && cur.Score >= total - 1e-12) continue;

                    var masks = new int[i + 1];
                    Array.Copy(state.Masks, masks, i);
                    masks[i] = mask;
                    next[r] = (total, masks);
                }
            }
            states = next;
        }

        if (states.Count == 0)
            throw new InvalidOperationException("Inget system ryms inom radbudgeten.");

        return states
            .OrderByDescending(kv => kv.Value.Score)
            .ThenBy(kv => kv.Key)
            .First().Value.Masks;
    }

    /// <summary>α·ln P(rätt tecken med) + (1−α)·ln Σ p/s.</summary>
    public static double MatchScore(MatchInput input, int mask, double alpha)
    {
        double cover = 0, value = 0;
        for (int o = 0; o < 3; o++)
        {
            if ((mask & (1 << o)) == 0) continue;
            cover += input.P[o];
            value += input.P[o] / input.S[o];
        }
        return alpha * Math.Log(Math.Max(cover, 1e-12)) + (1 - alpha) * Math.Log(Math.Max(value, 1e-12));
    }

    private static double ValueIndex(MatchInput input, int mask)
    {
        double sum = 0;
        int count = 0;
        for (int o = 0; o < 3; o++)
        {
            if ((mask & (1 << o)) == 0) continue;
            sum += input.P[o] / input.S[o];
            count++;
        }
        return count == 0 ? 0 : sum / count;
    }

    // -------------------------------------------------------------------------
    // Hjälpare
    // -------------------------------------------------------------------------

    public static MatchInput ToInput(MatchAnalysis a)
    {
        var p = ProbabilityMath.ToArray(ProbabilityMath.Normalize(ProbabilityMath.ToArray(a.StatisticalProbability)));
        var s = ProbabilityMath.ToArray(ProbabilityMath.Normalize(
            ProbabilityMath.ToArray(a.PublicDistribution).Select(x => Math.Max(x, MinShare)).ToArray()));
        return new MatchInput(p, s);
    }

    public static int ToMask(IEnumerable<string> outcomes)
    {
        int mask = 0;
        foreach (var o in outcomes)
        {
            mask |= o.ToUpperInvariant() switch
            {
                "1" => 1,
                "X" => 2,
                "2" => 4,
                _ => 0
            };
        }
        return mask == 0 ? 7 : mask;
    }

    public static List<string> FromMask(int mask)
    {
        var list = new List<string>();
        if ((mask & 1) != 0) list.Add("1");
        if ((mask & 2) != 0) list.Add("X");
        if ((mask & 4) != 0) list.Add("2");
        return list;
    }

    private static string BuildSummary(List<MatchSelection> selections, int totalRows, int overrideCount, SystemMetrics metrics)
    {
        int hel = selections.Count(s => s.SelectedOutcomes.Count == 3);
        int halv = selections.Count(s => s.SelectedOutcomes.Count == 2);
        int spik = selections.Count(s => s.SelectedOutcomes.Count == 1);

        var parts = new List<string>();
        if (hel > 0) parts.Add($"{hel} helgardering{(hel > 1 ? "ar" : "")}");
        if (halv > 0) parts.Add($"{halv} halvgardering{(halv > 1 ? "ar" : "")}");
        if (spik > 0) parts.Add($"{spik} spik{(spik > 1 ? "ar" : "")}");
        if (overrideCount > 0) parts.Add($"{overrideCount} manuellt satta");

        var text = $"System med {totalRows} rader: {string.Join(", ", parts)}. " +
                   $"Chans till 13 rätt: {FormatChance(metrics.P13)}, minst 10 rätt: {metrics.P10Plus:P0}.";

        if (metrics.ExpectedReturnSek is { } ev && metrics.ExpectedRoi is { } roi)
            text += $" Förväntad återbetalning {ev:N0} kr ({(roi >= 0 ? "+" : "")}{roi:P0}).";

        return text;
    }

    private static string FormatChance(double p) =>
        p <= 0 ? "0" : p >= 0.01 ? $"{p:P1}" : $"1 på {Math.Round(1 / p):N0}";
}
