using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Tests;

public class CrowdModelTests
{
    [Fact]
    public void Player_types_add_up_to_the_public_distribution()
    {
        double[] shares = [0.72, 0.18, 0.10];
        var types = CrowdModel.Fitted.Split(shares);

        for (int o = 0; o < 3; o++)
            Assert.Equal(shares[o], types.Select((t, i) => CrowdModel.Weights[i] * t[o]).Sum(), 4);
        Assert.All(types, t => Assert.Equal(1, t.Sum(), 9));
        Assert.True(types[^1][0] > shares[0] && types[0][0] < shares[0]);   // favoritspelare och spridare
    }

    [Fact]
    public void Identical_players_reproduce_the_simple_model()
    {
        var matches = Enumerable.Range(0, 5).Select(_ => new MatchInput([0.5, 0.3, 0.2], [0.6, 0.25, 0.15])).ToList();
        int[] masks = [1, 3, 1, 7, 1];
        var simple = new PoolContext(100_000, 1, 0.65, 0, new Dictionary<int, double> { [5] = 0.6, [4] = 0.4 });
        var same = simple with { Crowd = new CrowdModel(0, [0, 0]) };

        double Roi(PoolContext pool) => new SystemEvaluator().Evaluate(matches, masks, pool, 200_000).ExpectedRoi!.Value;
        Assert.InRange(Roi(same) - Roi(simple), -0.02, 0.02);
    }

    [Fact]
    public void Upsets_are_shared_with_more_people_than_the_simple_model_says()
    {
        // Alla tretton skrällar: utan spelartyper blir medvinnarna orimligt få
        var types = CrowdModel.Fitted.Split([0.7, 0.2, 0.1]);
        double mixed = types.Select((t, i) => CrowdModel.Weights[i] * Math.Pow(t[2], 13)).Sum();
        Assert.True(mixed > 2 * Math.Pow(0.1, 13));
    }
}

public class SystemReturnDisplayTests
{
    private static readonly IConfiguration NoConfig = new ConfigurationBuilder().Build();
    private readonly SystemService _service = new(new SystemEvaluator(), NullLogger<SystemService>.Instance);

    private static MatchAnalysis Analysis(int nr, double[] p, double[] s, bool lot = false) => new(
        nr, $"H{nr}", $"B{nr}", ProbabilityMath.FromArray(s), ProbabilityMath.FromArray(p), null, null, null, null,
        new ValueEdge(0, 0, 0), new ValueRatio(1, 1, 1), "1", "1", "medium", "", lot);

    private static List<MatchAnalysis> Round(int count = 13) => Enumerable.Range(0, count)
        .Select(i => (Fav: 0.40 + 0.025 * i, Draw: 0.28 - 0.008 * i))
        .Select((x, i) => Analysis(i + 1,
            [x.Fav, x.Draw, 1 - x.Fav - x.Draw],
            [x.Fav + 0.08, x.Draw - 0.04, 1 - x.Fav - x.Draw - 0.04]))
        .ToList();

    private static PoolContext Pool(PoolForecast forecast) => SystemEvaluator.FromDraw(
        new Draw("1", "stryktipset", DateTime.UtcNow, 0, [], Turnover: (decimal)forecast.CurrentTurnover), NoConfig, forecast)!;

    [Fact]
    public void Shows_a_range_around_the_expected_return()
    {
        var m = _service.OptimizeSystem(Round(), 96, pool: Pool(new(12_000_000, 25_000_000, 3_000_000, 0.28))).Metrics;

        Assert.Null(m.ReturnNote);
        Assert.Equal(25_000_000, m.TurnoverSek);
        Assert.Equal(3_000_000, m.RolloverSek);
        Assert.True(m.RoiLow < m.ExpectedRoi && m.ExpectedRoi < m.RoiHigh);
        Assert.True(m.RoiWithoutTop < m.ExpectedRoi);
        Assert.InRange(m.ProfitChance!.Value, 0.001, m.P10Plus);
    }

    [Fact]
    public void Hides_the_return_but_not_the_chances_early_in_the_week()
    {
        var early = _service.OptimizeSystem(Round(), 96, pool: Pool(new(1_000_000, 25_000_000, 0, 0.28)));
        var later = _service.OptimizeSystem(Round(), 96, pool: Pool(new(12_000_000, 25_000_000, 0, 0.28)));

        Assert.Equal("early", early.Metrics.ReturnNote);
        Assert.Null(early.Metrics.ExpectedRoi);
        Assert.Null(early.Metrics.RoiLow);
        Assert.Null(early.Metrics.ProfitChance);
        Assert.DoesNotContain("plus", early.Summary);
        Assert.True(early.Metrics.P13 > 0);
        // Valet bygger på prognosen, så det är detsamma tidigt som sent
        Assert.Equal(later.Selections.Select(s => string.Join("", s.SelectedOutcomes)), early.Selections.Select(s => string.Join("", s.SelectedOutcomes)));
    }

    [Fact]
    public void Without_history_the_return_is_hidden()
    {
        var m = _service.OptimizeSystem(Round(), 96, pool: Pool(new(12_000_000, null, null, 0.28))).Metrics;
        Assert.Equal("no-history", m.ReturnNote);
        Assert.Null(m.ExpectedRoi);
        Assert.Null(m.RolloverSek);
    }

    [Fact]
    public void Chances_use_probabilities_shrunk_towards_the_public()
    {
        var analyses = Round();
        var s = _service.OptimizeSystem(analyses, 1, risk: 1);
        double expected = analyses
            .Select(a => ProbabilityMath.ShrinkToPublic(ProbabilityMath.ToArray(a.StatisticalProbability), ProbabilityMath.ToArray(a.PublicDistribution), 0.65))
            .Select((p, i) => SystemEvaluator.Covered(p, SystemService.ToMask(s.Selections[i].SelectedOutcomes)))
            .Aggregate(1.0, (a, b) => a * b);
        Assert.Equal(expected, s.Metrics.P13, 5);
    }

    [Fact]
    public void Missing_match_is_not_counted_as_correct()
    {
        var full = Round();
        var twelve = full.Take(12).ToList();
        var pool = Pool(new(12_000_000, 25_000_000, 0, 0.28));

        // Samma som om den trettonde matchen hade varit en ren gissning
        var guess = twelve.Append(Analysis(13, [1 / 3.0, 1 / 3.0, 1 / 3.0], [1 / 3.0, 1 / 3.0, 1 / 3.0])).ToList();
        var locks = new List<MatchOverride> { new(13, ["1"]) };
        var a = _service.OptimizeSystem(twelve, 96, risk: 0.5, pool: pool);
        var b = _service.OptimizeSystem(guess, 96, locks, risk: 0.5, pool: pool);

        Assert.Equal(12, a.Selections.Count);
        Assert.Equal(1, a.Metrics.MissingMatches);
        Assert.Equal(0, b.Metrics.MissingMatches);
        Assert.Equal(b.Metrics.P13, a.Metrics.P13, 12);
        Assert.Equal(b.Metrics.ExpectedRoi, a.Metrics.ExpectedRoi);
        Assert.True(a.Metrics.ExpectedReturnByDivision!["13"] > 0);
    }

    [Fact]
    public void Announced_jackpot_is_the_whole_pot_and_never_added_to_the_rollover()
    {
        // Stryktipset 4977: potten för 13 rätt var 34 miljoner, varav 21,4 utöver omsättningens egen del
        double Extra(decimal jackpot, double rollover) => SystemEvaluator.FromDraw(
            new Draw("1", "stryktipset", DateTime.UtcNow, 0, [], Turnover: 48_400_000, JackpotAmount: jackpot),
            NoConfig, new(48_400_000, 25_000_000, rollover, 0.28))!.JackpotAmount;

        Assert.Equal(34_000_000 - 48_400_000 * 0.65 * 0.40, Extra(34_000_000, 5_000_000), 3);
        Assert.Equal(5_000_000, Extra(10_000_000, 5_000_000));
        Assert.Equal(5_000_000, Extra(0, 5_000_000));
    }

    [Theory]
    [InlineData(0.3366)]   // ungefär 1 på 1,4 miljoner
    [InlineData(0.05)]
    public void Tiny_chance_of_13_is_not_rounded_away(double p)
    {
        var matches = Enumerable.Repeat(new MatchInput([p, (1 - p) / 2, (1 - p) / 2], [0.4, 0.3, 0.3]), 13).ToList();
        var p13 = new SystemEvaluator().Evaluate(matches, Enumerable.Repeat(1, 13).ToArray(), null).P13;
        Assert.Equal(1, p13 / Math.Pow(p, 13), 9);
    }
}

public class LotteryTests
{
    private static JsonNode Event(string comment, bool cancelled = true) =>
        new JsonObject { ["cancelled"] = cancelled, ["eventComment"] = comment };

    [Theory]
    [InlineData("Uppskjuten. Procentfördelning vid lottning: 57-24-19", 57, 24, 19)]
    [InlineData("Fördelning vid lottning: 5-5-6 (publiceras lördag ca 16:45)", 5, 5, 6)]
    public void Reads_the_chances_from_the_comment(string comment, int one, int x, int two) =>
        Assert.Equal(new Distribution(one, x, two), DrawService.ReadLottery(Event(comment)));

    [Fact]
    public void Ignores_matches_that_are_played_or_have_no_chances()
    {
        Assert.Null(DrawService.ReadLottery(Event("Fördelning vid lottning: 5-5-6", cancelled: false)));
        Assert.Null(DrawService.ReadLottery(Event("Uppskjuten!")));
        Assert.Null(DrawService.ReadLottery(new JsonObject()));
    }

    [Fact]
    public async Task Cancelled_match_uses_the_lottery_and_is_not_shrunk()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Model:UseClaude"] = "false" }).Build();
        var analysis = new AnalysisService(null!, new PoissonService(-0.1), new MemoryCache(new MemoryCacheOptions()), config,
            NullLogger<AnalysisService>.Instance);
        var matches = Enumerable.Range(1, 13).Select(i => new Match(i, "H", "B", DateTime.UtcNow, new Odds(1.2m, 7m, 15m),
            new Distribution(80, 12, 8), i == 1 ? new Distribution(5, 5, 6) : null)).ToList();
        var analyses = await analysis.AnalyzeDrawAsync(new Draw("1", "stryktipset", DateTime.UtcNow, 0, matches), []);

        Assert.True(analyses[0].DrawnByLot);
        Assert.Null(analyses[0].MarketProbability);
        Assert.Equal(6 / 16.0, analyses[0].StatisticalProbability.Away, 4);
        Assert.False(analyses[1].DrawnByLot);

        var service = new SystemService(new SystemEvaluator(), NullLogger<SystemService>.Instance);
        var locks = Enumerable.Range(2, 12).Select(i => new MatchOverride(i, ["1", "X", "2"])).Append(new(1, ["2"])).ToList();
        Assert.Equal(6 / 16.0, service.OptimizeSystem(analyses, 1, locks, risk: 1).Metrics.P13, 4);
    }
}
