using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class TeamRatingsTests
{
    private static readonly DateTime Start = new(2026, 8, 1);

    /// <summary>Dubbelserie där målen är exakt de förväntade (avrundat) för kända styrkor.</summary>
    private static List<FdMatch> League(Dictionary<string, (double Att, double Def)> teams, int rounds = 4)
    {
        var list = new List<FdMatch>();
        int day = 0;
        for (int r = 0; r < rounds; r++)
            foreach (var h in teams)
            foreach (var a in teams)
            {
                if (h.Key == a.Key) continue;
                double l = 1.2 * 1.3 * h.Value.Att * a.Value.Def, mu = 1.2 * a.Value.Att * h.Value.Def;
                // Fördela decimalerna jämnt över omgångarna så att snittet blir rätt
                int hg = (int)Math.Floor(l + (r + 0.5) / rounds - 0.5 + 0.5);
                int ag = (int)Math.Floor(mu + (r + 0.5) / rounds - 0.5 + 0.5);
                list.Add(new FdMatch("T1", "2627", Start.AddDays(day++ / 3), h.Key, a.Key, hg, ag));
            }
        return list;
    }

    [Fact]
    public void Fit_RanksTeamsByStrength_AndAdjustsForOpponents()
    {
        var teams = new Dictionary<string, (double, double)>
        {
            ["Stark"] = (1.6, 0.6), ["Medel"] = (1.0, 1.0), ["Svag"] = (0.6, 1.6), ["Medel2"] = (1.0, 1.0),
        };
        var matches = League(teams);
        var fit = TeamRatings.Fit(matches, matches.Max(m => m.Date).AddDays(1), new RatingOptions(PriorMatches: 0.5))!;

        Assert.True(fit.Teams["Stark"].Attack > fit.Teams["Medel"].Attack);
        Assert.True(fit.Teams["Medel"].Attack > fit.Teams["Svag"].Attack);
        Assert.True(fit.Teams["Stark"].Defence < fit.Teams["Svag"].Defence);

        var (lStrong, muWeak) = fit.Predict("Stark", "Svag")!.Value;
        var (lWeak, muStrong) = fit.Predict("Svag", "Stark")!.Value;
        Assert.True(lStrong > muWeak * 2);
        Assert.True(muStrong > lWeak);
        Assert.InRange(fit.Home, 1.05, 1.6);
    }

    [Fact]
    public void Fit_IgnoresMatchesOnOrAfterCutoff()
    {
        var teams = new Dictionary<string, (double, double)> { ["A"] = (1, 1), ["B"] = (1, 1), ["C"] = (1, 1) };
        var matches = League(teams, rounds: 6);
        var cutoff = Start.AddDays(4);
        var before = TeamRatings.Fit(matches.Where(m => m.Date < cutoff), cutoff);
        var withFuture = TeamRatings.Fit(matches.Append(
            new FdMatch("T1", "2627", cutoff, "A", "B", 9, 0)), cutoff);
        Assert.Equal(before?.Teams["A"].Attack, withFuture?.Teams["A"].Attack);
    }

    [Fact]
    public void Fit_ShrinksTowardsAverage_WithStrongerPrior()
    {
        var teams = new Dictionary<string, (double, double)> { ["Stark"] = (1.8, 0.6), ["X"] = (1, 1), ["Y"] = (1, 1), ["Z"] = (0.7, 1.3) };
        var matches = League(teams, rounds: 3);
        var asOf = matches.Max(m => m.Date).AddDays(1);
        var weak = TeamRatings.Fit(matches, asOf, new RatingOptions(PriorMatches: 1))!;
        var strong = TeamRatings.Fit(matches, asOf, new RatingOptions(PriorMatches: 20))!;
        Assert.True(Math.Abs(strong.Teams["Stark"].Attack - 1) < Math.Abs(weak.Teams["Stark"].Attack - 1));
    }

    [Fact]
    public void Fit_ReturnsNull_WithTooFewMatches()
    {
        var few = Enumerable.Range(0, 10)
            .Select(i => new FdMatch("T1", "2627", Start.AddDays(i), "A", "B", 1, 1));
        Assert.Null(TeamRatings.Fit(few, Start.AddDays(30)));
    }

    [Fact]
    public void Predict_ReturnsNull_ForUnknownTeam()
    {
        var teams = new Dictionary<string, (double, double)> { ["A"] = (1, 1), ["B"] = (1, 1), ["C"] = (1, 1), ["D"] = (1, 1) };
        var matches = League(teams);
        var fit = TeamRatings.Fit(matches, matches.Max(m => m.Date).AddDays(1))!;
        Assert.Null(fit.Predict("A", "Okänt"));
    }
}
