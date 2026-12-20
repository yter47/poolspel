using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class GoalModelTests
{
    [Fact]
    public void ScoreMatrix_SumsToOne_AndMatchesOutcomeProbabilities()
    {
        var m = GoalModel.ScoreMatrix(1.6, 1.1, -0.1);
        Assert.Equal(1.0, GoalModel.Prob(m, (_, _) => true), 9);

        var x = GoalModel.OneXTwo(m);
        var reference = PoissonService.OutcomeProbabilities(1.6, 1.1, -0.1);
        for (int i = 0; i < 3; i++) Assert.Equal(reference[i], x[i], 9);
    }

    [Fact]
    public void OverAndUnder_HalfLine_AreComplementary()
    {
        var m = GoalModel.ScoreMatrix(1.4, 1.2, -0.1);
        double over = GoalModel.Prob(m, (h, a) => h + a > 2.5);
        double under = GoalModel.Prob(m, (h, a) => h + a < 2.5);
        Assert.Equal(1.0, over + under, 9);
    }

    [Fact]
    public void Devig_RemovesMargin_AndKeepsFavouriteShareHigher()
    {
        var p = GoalModel.Devig([1.93, 4.1, 3.9]);
        Assert.Equal(1.0, p.Sum(), 9);
        // Potensmetoden: favoriten tappar relativt sett mindre än skrällarna
        double q1 = 1 / 1.93, q2 = 1 / 3.9;
        Assert.True(p[0] / q1 > p[2] / q2);
    }

    [Fact]
    public void Devig_TwoWay_FairOddsUnchanged()
    {
        var p = GoalModel.Devig([2.0, 2.0]);
        Assert.Equal(0.5, p[0], 6);
        Assert.Equal(0.5, p[1], 6);
    }

    [Fact]
    public void FitToMarket_RecoversLambdas()
    {
        var truth = GoalModel.ScoreMatrix(1.8, 0.9, -0.1);
        var x = GoalModel.OneXTwo(truth);
        double over25 = GoalModel.Prob(truth, (h, a) => h + a >= 3);

        var (l, u) = GoalModel.FitToMarket(x, over25, -0.1);
        Assert.Equal(1.8, l, 1);
        Assert.Equal(0.9, u, 1);
    }

    [Fact]
    public void LogPool_EqualInputs_ReturnsSame()
    {
        double[] a = [0.5, 0.3, 0.2];
        var p = GoalModel.LogPool(a, 0.65, a, 0.35);
        for (int i = 0; i < 3; i++) Assert.Equal(a[i], p[i], 9);
    }
}
