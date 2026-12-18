using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>En sparad matchanalys med känt resultat.</summary>
public record BacktestRecord(
    int RoundId,
    int EventNumber,
    string CorrectSign,
    AnalysisProbability Final,
    AnalysisProbability? Market,
    AnalysisProbability? Poisson,
    AnalysisProbability? Public,
    string Recommendation,
    string Confidence);

/// <summary>
/// Utvärderar sparade analyser mot facit. Ren beräkning, inga beroenden.
/// </summary>
public static class BacktestCalculator
{
    private const double ValueThreshold = 1.2;

    public static AccuracyStatsDto Calculate(IReadOnlyList<BacktestRecord> input, double currentPoissonWeight)
    {
        // Samma omgång kan ha flera sparade system med samma analys – räkna varje match en gång
        var records = input
            .GroupBy(r => (r.RoundId, r.EventNumber))
            .Select(g => g.First())
            .Where(r => r.CorrectSign is "1" or "X" or "2")
            .ToList();

        int total = records.Count;
        int correct = 0, highTotal = 0, highCorrect = 0, posEdgeTotal = 0, posEdgeCorrect = 0;
        var byOutcome = new Dictionary<string, (int Recommended, int Correct)>
        {
            ["1"] = (0, 0), ["X"] = (0, 0), ["2"] = (0, 0)
        };

        foreach (var r in records)
        {
            bool hit = r.Recommendation.Equals(r.CorrectSign, StringComparison.OrdinalIgnoreCase);
            if (hit) correct++;

            if (r.Confidence == "high")
            {
                highTotal++;
                if (hit) highCorrect++;
            }

            if (r.Public is not null && ProbabilityMath.Get(r.Final, r.Recommendation) > ProbabilityMath.Get(r.Public, r.Recommendation))
            {
                posEdgeTotal++;
                if (hit) posEdgeCorrect++;
            }

            var rec = r.Recommendation.ToUpperInvariant();
            if (byOutcome.TryGetValue(rec, out var oc))
                byOutcome[rec] = (oc.Recommended + 1, oc.Correct + (hit ? 1 : 0));
        }

        var sources = new Dictionary<string, SourceScoreDto>
        {
            ["final"] = Score(records, r => r.Final),
        };
        AddIfAny(sources, "market", records, r => r.Market);
        AddIfAny(sources, "poisson", records, r => r.Poisson);
        AddIfAny(sources, "public", records, r => r.Public);

        return new AccuracyStatsDto(
            TotalRoundsWithResults: records.Select(r => r.RoundId).Distinct().Count(),
            TotalMatchesAnalyzed: total,
            OverallAccuracy: Ratio(correct, total),
            HighConfidenceAccuracy: Ratio(highCorrect, highTotal),
            PositiveEdgeAccuracy: Ratio(posEdgeCorrect, posEdgeTotal),
            ByOutcome: byOutcome.ToDictionary(kv => kv.Key,
                kv => new OutcomeAccuracyDto(kv.Value.Recommended, kv.Value.Correct, Ratio(kv.Value.Correct, kv.Value.Recommended))),
            SourceScores: sources,
            Calibration: Calibrate(records),
            WeightFit: FitWeight(records, currentPoissonWeight),
            ValueBacktest: ValueBacktest(records));
    }

    private static void AddIfAny(Dictionary<string, SourceScoreDto> target, string name,
        List<BacktestRecord> records, Func<BacktestRecord, AnalysisProbability?> pick)
    {
        var score = Score(records, pick);
        if (score.Count > 0) target[name] = score;
    }

    public static SourceScoreDto Score(IEnumerable<BacktestRecord> records, Func<BacktestRecord, AnalysisProbability?> pick)
    {
        int n = 0;
        double rps = 0, logLoss = 0, brier = 0;
        foreach (var r in records)
        {
            var p = pick(r);
            if (p is null) continue;
            int idx = ProbabilityMath.SignIndex(r.CorrectSign);
            var norm = ProbabilityMath.Normalize(ProbabilityMath.ToArray(p));
            rps += ProbabilityMath.Rps(norm, idx);
            logLoss += ProbabilityMath.LogLoss(norm, idx);
            brier += ProbabilityMath.Brier(norm, idx);
            n++;
        }
        return n == 0
            ? new SourceScoreDto(0, 0, 0, 0)
            : new SourceScoreDto(n, Math.Round(rps / n, 4), Math.Round(logLoss / n, 4), Math.Round(brier / n, 4));
    }

    private static List<CalibrationBucketDto> Calibrate(List<BacktestRecord> records)
    {
        var buckets = Enumerable.Range(0, 10).Select(_ => (Count: 0, SumP: 0.0, Hits: 0)).ToArray();

        foreach (var r in records)
        {
            var p = ProbabilityMath.ToArray(r.Final);
            int idx = ProbabilityMath.SignIndex(r.CorrectSign);
            for (int o = 0; o < 3; o++)
            {
                int b = Math.Clamp((int)(p[o] * 10), 0, 9);
                buckets[b] = (buckets[b].Count + 1, buckets[b].SumP + p[o], buckets[b].Hits + (o == idx ? 1 : 0));
            }
        }

        return buckets
            .Select((b, i) => new CalibrationBucketDto(
                From: i / 10.0,
                To: (i + 1) / 10.0,
                Count: b.Count,
                AvgPredicted: b.Count == 0 ? 0 : Math.Round(b.SumP / b.Count, 3),
                ObservedFrequency: Ratio(b.Hits, b.Count)))
            .Where(b => b.Count > 0)
            .ToList();
    }

    /// <summary>Rutnätssökning (steg 0.05) efter den modellvikt som ger lägst RPS.</summary>
    private static WeightFitDto? FitWeight(List<BacktestRecord> records, double currentWeight)
    {
        var both = records.Where(r => r.Market is not null && r.Poisson is not null).ToList();
        if (both.Count == 0) return null;

        double RpsAt(double w) => both.Average(r =>
        {
            var blend = ProbabilityMath.LogPool([(r.Market!, 1 - w), (r.Poisson!, w)]);
            return ProbabilityMath.Rps(blend, ProbabilityMath.SignIndex(r.CorrectSign));
        });

        var best = Enumerable.Range(0, 21)
            .Select(i => i * 0.05)
            .Select(w => (W: w, Rps: w == 0 ? both.Average(r => ProbabilityMath.Rps(r.Market!, ProbabilityMath.SignIndex(r.CorrectSign))) : RpsAt(w)))
            .OrderBy(x => x.Rps)
            .First();

        double cw = Math.Clamp(currentWeight, 0, 1);
        return new WeightFitDto(both.Count, Math.Round(best.W, 2), Math.Round(best.Rps, 4), Math.Round(cw, 2), Math.Round(RpsAt(cw), 4));
    }

    private static ValueBacktestDto? ValueBacktest(List<BacktestRecord> records)
    {
        int picks = 0, hits = 0;
        double shareSum = 0, payoutSum = 0;

        foreach (var r in records.Where(r => r.Public is not null))
        {
            var p = ProbabilityMath.ToArray(r.Final);
            var s = ProbabilityMath.ToArray(r.Public!);
            int idx = ProbabilityMath.SignIndex(r.CorrectSign);

            for (int o = 0; o < 3; o++)
            {
                double share = Math.Max(s[o], 0.005);
                if (p[o] < 0.10 || p[o] / share < ValueThreshold) continue;

                picks++;
                shareSum += share;
                if (o == idx)
                {
                    hits++;
                    payoutSum += 1 / share;
                }
            }
        }

        if (picks == 0) return null;
        return new ValueBacktestDto(picks, hits, Ratio(hits, picks), Math.Round(shareSum / picks, 3), Math.Round(payoutSum / picks, 3));
    }

    private static double Ratio(int num, int den) => den == 0 ? 0 : Math.Round((double)num / den, 3);
}
