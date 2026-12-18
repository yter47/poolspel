using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Tests;

public class ProbabilityMathTests
{
    [Fact]
    public void DevigPower_SumsToOne_AndTakesMoreMarginFromLongshot()
    {
        // Liverpool–Tottenham, odds från Svenska Spel
        var p = ProbabilityMath.DevigPower(1.84m, 4.10m, 4.25m)!;

        Assert.Equal(1.0, p.Home + p.Draw + p.Away, 9);

        // Proportionell normalisering som jämförelse
        double sum = 1 / 1.84 + 1 / 4.10 + 1 / 4.25;
        double propHome = 1 / 1.84 / sum;
        double propAway = 1 / 4.25 / sum;

        Assert.True(p.Home > propHome, "Potensmetoden ska ge favoriten högre sannolikhet än proportionell");
        Assert.True(p.Away < propAway, "...och skrällen lägre");
    }

    [Fact]
    public void DevigPower_InvalidOdds_ReturnsNull()
    {
        Assert.Null(ProbabilityMath.DevigPower(0m, 3.4m, 2.1m));
        Assert.Null(ProbabilityMath.DevigPower(1.0m, 3.4m, 2.1m));
    }

    [Fact]
    public void DevigPower_NoMargin_IsProportional()
    {
        var p = ProbabilityMath.DevigPower(2m, 4m, 4m)!;
        Assert.Equal(0.5, p.Home, 9);
        Assert.Equal(0.25, p.Draw, 9);
    }

    [Fact]
    public void LogPool_SingleSource_ReturnsSource()
    {
        var a = new AnalysisProbability(0.5, 0.3, 0.2);
        var r = ProbabilityMath.LogPool([(a, 1.0)]);
        Assert.Equal(0.5, r.Home, 9);
        Assert.Equal(0.3, r.Draw, 9);
    }

    [Fact]
    public void LogPool_TwoSources_LiesBetween()
    {
        var a = new AnalysisProbability(0.6, 0.25, 0.15);
        var b = new AnalysisProbability(0.4, 0.30, 0.30);
        var r = ProbabilityMath.LogPool([(a, 0.5), (b, 0.5)]);

        Assert.Equal(1.0, r.Home + r.Draw + r.Away, 9);
        Assert.InRange(r.Home, 0.4, 0.6);
        Assert.InRange(r.Away, 0.15, 0.30);
    }

    [Fact]
    public void Rps_KnownValues()
    {
        // Perfekt prognos
        Assert.Equal(0, ProbabilityMath.Rps(new AnalysisProbability(1, 0, 0), 0), 12);
        // Likafördelning, hemmaseger: ½((1/3 − 1)² + (2/3 − 1)²) = 5/18
        Assert.Equal(5.0 / 18, ProbabilityMath.Rps(new AnalysisProbability(1.0 / 3, 1.0 / 3, 1.0 / 3), 0), 12);
        // RPS straffar "fel håll" hårdare: tippat 1 men det blev 2 är värre än det blev X
        var homeFav = new AnalysisProbability(0.8, 0.1, 0.1);
        Assert.True(ProbabilityMath.Rps(homeFav, 2) > ProbabilityMath.Rps(homeFav, 1));
    }

    [Fact]
    public void PoissonBinomial_MatchesBinomialAndSumsToOne()
    {
        var dist = ProbabilityMath.PoissonBinomial([0.5, 0.5, 0.5]);
        Assert.Equal([0.125, 0.375, 0.375, 0.125], dist.Select(d => Math.Round(d, 9)).ToArray());

        var mixed = ProbabilityMath.PoissonBinomial([0.9, 0.2, 0.6, 0.35]);
        Assert.Equal(1.0, mixed.Sum(), 12);
        Assert.Equal(0.9 * 0.2 * 0.6 * 0.35, mixed[4], 12);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(3.0)]
    [InlineData(40.0)]
    public void ExpectedShare_SingleRow_MatchesClosedForm(double lambda)
    {
        double expected = (1 - Math.Exp(-lambda)) / lambda;
        Assert.Equal(expected, ProbabilityMath.ExpectedShare(1, lambda), 9);
    }

    [Fact]
    public void ExpectedShare_NoCompetition_SplitsBetweenOwnRows()
    {
        Assert.Equal(0.25, ProbabilityMath.ExpectedShare(4, 0), 12);
    }
}
