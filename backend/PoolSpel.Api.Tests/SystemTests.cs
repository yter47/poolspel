using System.Numerics;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class SystemOptimizerTests
{
    private static MatchInput M(double p1, double px, double p2, double s1, double sx, double s2) =>
        new([p1, px, p2], [s1, sx, s2]);

    private static readonly List<MatchInput> Five =
    [
        M(0.70, 0.18, 0.12, 0.80, 0.13, 0.07),
        M(0.40, 0.30, 0.30, 0.45, 0.30, 0.25),
        M(0.34, 0.33, 0.33, 0.30, 0.20, 0.50),
        M(0.55, 0.25, 0.20, 0.40, 0.30, 0.30),
        M(0.20, 0.25, 0.55, 0.15, 0.20, 0.65),
    ];

    [Theory]
    [InlineData(1, 1.0)]
    [InlineData(8, 0.7)]
    [InlineData(24, 0.5)]
    [InlineData(48, 0.0)]
    [InlineData(100, 1.0)]
    public void Solve_MatchesBruteForce(int maxRows, double alpha)
    {
        var none = new int?[Five.Count];
        var masks = SystemService.Solve(Five, none, maxRows, alpha);
        double dpScore = masks.Select((m, i) => SystemService.MatchScore(Five[i], m, alpha)).Sum();

        double best = double.NegativeInfinity;
        foreach (var combo in AllCombos(Five.Count))
        {
            long rows = combo.Aggregate(1L, (acc, m) => acc * BitOperations.PopCount((uint)m));
            if (rows > maxRows) continue;
            best = Math.Max(best, combo.Select((m, i) => SystemService.MatchScore(Five[i], m, alpha)).Sum());
        }

        Assert.Equal(best, dpScore, 9);
        Assert.True(masks.Aggregate(1L, (acc, m) => acc * BitOperations.PopCount((uint)m)) <= maxRows);
    }

    [Fact]
    public void Solve_RespectsForcedChoices()
    {
        var forced = new int?[] { 4, null, null, null, 3 };   // match 1 låst till "2", match 5 till "1X"
        var masks = SystemService.Solve(Five, forced, 16, 0.7);
        Assert.Equal(4, masks[0]);
        Assert.Equal(3, masks[4]);
    }

    [Fact]
    public void Solve_SafeMode_GardersTheUncertainMatch()
    {
        // Med en helgardering till förfogande (3 rader) och α = 1 ska den läggas på den jämnaste matchen
        var masks = SystemService.Solve(Five, new int?[Five.Count], 3, 1.0);
        Assert.Equal(7, masks[2]);
    }

    [Fact]
    public void Solve_ValueMode_PrefersUnderplayedSign()
    {
        // Match 3: X är troligt (33 %) men bara 20 % spelat → kvot 1.65
        var masks = SystemService.Solve(Five, new int?[Five.Count], 1, 0.3);
        Assert.Equal(2, masks[2]);
    }

    [Fact]
    public void Masks_RoundTrip()
    {
        Assert.Equal(5, SystemService.ToMask(["1", "2"]));
        Assert.Equal(["1", "X", "2"], SystemService.FromMask(7));
    }

    private static IEnumerable<int[]> AllCombos(int n)
    {
        var current = new int[n];
        IEnumerable<int[]> Rec(int i)
        {
            if (i == n) { yield return (int[])current.Clone(); yield break; }
            for (int m = 1; m <= 7; m++)
            {
                current[i] = m;
                foreach (var c in Rec(i + 1)) yield return c;
            }
        }
        return Rec(0);
    }
}

public class SystemEvaluatorTests
{
    private readonly SystemEvaluator _evaluator = new();

    [Fact]
    public void SingleRow_P13_IsProductOfProbabilities()
    {
        var matches = new List<MatchInput>
        {
            new([0.6, 0.25, 0.15], [0.6, 0.25, 0.15]),
            new([0.5, 0.30, 0.20], [0.5, 0.30, 0.20]),
            new([0.4, 0.30, 0.30], [0.4, 0.30, 0.30]),
        };
        var m = _evaluator.Evaluate(matches, [1, 1, 1], pool: null);

        Assert.Equal(0.6 * 0.5 * 0.4, m.P13, 6);
        Assert.Equal(1.5, m.ExpectedBestCorrect, 6);
        Assert.Null(m.ExpectedReturnSek);
    }

    [Fact]
    public void FairPublic_NoEdge_RoiEqualsTakeout()
    {
        // Om vår bedömning = folkets fördelning finns inget värde: förväntad ROI ≈ återbetalning − 1
        var matches = Enumerable.Range(0, 3)
            .Select(_ => new MatchInput([0.5, 0.3, 0.2], [0.5, 0.3, 0.2]))
            .ToList();
        var pool = new PoolContext(
            Turnover: 2_000_000, RowPrice: 1, ReturnRate: 0.65, JackpotAmount: 0,
            DivisionShares: new Dictionary<int, double> { [3] = 1.0 });

        var m = _evaluator.Evaluate(matches, [7, 7, 7], pool, simulations: 20000);

        Assert.Equal(1.0, m.P13, 9);
        Assert.NotNull(m.ExpectedRoi);
        Assert.InRange(m.ExpectedRoi!.Value, -0.38, -0.32);
    }

    [Fact]
    public void UnderplayedOutcome_GivesPositiveRoi()
    {
        // Utfallet "2" är 40 % troligt men bara 10 % spelat i alla tre matcher
        var matches = Enumerable.Range(0, 3)
            .Select(_ => new MatchInput([0.4, 0.2, 0.4], [0.6, 0.3, 0.1]))
            .ToList();
        var pool = new PoolContext(2_000_000, 1, 0.65, 0, new Dictionary<int, double> { [3] = 1.0 });

        var m = _evaluator.Evaluate(matches, [4, 4, 4], pool, simulations: 20000);

        Assert.True(m.ExpectedRoi > 0, $"ROI var {m.ExpectedRoi}");
    }
}

public class BacktestTests
{
    private static BacktestRecord R(int round, int ev, string correct, AnalysisProbability final, AnalysisProbability? market = null) =>
        new(round, ev, correct, final, market, null, new AnalysisProbability(0.4, 0.3, 0.3), "1", "medium");

    [Fact]
    public void DuplicateSystems_CountedOnce()
    {
        var p = new AnalysisProbability(0.5, 0.3, 0.2);
        var stats = BacktestCalculator.Calculate([R(1, 1, "1", p), R(1, 1, "1", p), R(1, 2, "X", p)], 0.35);

        Assert.Equal(2, stats.TotalMatchesAnalyzed);
        Assert.Equal(0.5, stats.OverallAccuracy, 3);
        Assert.Equal(2, stats.SourceScores["final"].Count);
        Assert.Equal(2, stats.SourceScores["public"].Count);
    }

    [Fact]
    public void WeightFit_FindsBetterSource()
    {
        // Marknaden har alltid rätt favorit, "modellen" har alltid fel → bästa modellvikt = 0
        var records = new List<BacktestRecord>();
        for (int i = 0; i < 30; i++)
        {
            records.Add(new BacktestRecord(i, 1, "1",
                Final: new AnalysisProbability(0.6, 0.2, 0.2),
                Market: new AnalysisProbability(0.7, 0.2, 0.1),
                Poisson: new AnalysisProbability(0.1, 0.2, 0.7),
                Public: new AnalysisProbability(0.5, 0.3, 0.2),
                Recommendation: "1", Confidence: "high"));
        }

        var stats = BacktestCalculator.Calculate(records, 0.35);
        Assert.NotNull(stats.WeightFit);
        Assert.Equal(0, stats.WeightFit!.BestPoissonWeight, 6);
        Assert.True(stats.WeightFit.BestRps < stats.WeightFit.CurrentRps);
    }
}

public class SdkSerializationTests
{
    [Fact]
    public void FallbacksDefault_SerializesAsDefaultString()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Anthropic.Models.Beta.Messages.Default());
        Assert.Equal("\"default\"", json);
    }
}
