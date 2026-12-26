using System.Text.Json.Nodes;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class DixonColesTests
{
    [Fact]
    public void RhoZero_EqualsPlainPoisson()
    {
        var probs = PoissonService.OutcomeProbabilities(1.0, 1.0, 0.0);
        // Symmetriska lag → lika chans till 1 och 2
        Assert.Equal(probs[0], probs[2], 9);
        // Oavgjort för två Poisson(1): Σ e^-2 / (k!)² ≈ 0.3085 (trunkerat vid 10 mål, normaliserat)
        Assert.Equal(0.30851, probs[1], 4);
    }

    [Fact]
    public void NegativeRho_IncreasesDraw()
    {
        var plain = PoissonService.OutcomeProbabilities(1.4, 1.1, 0.0);
        var dc = PoissonService.OutcomeProbabilities(1.4, 1.1, -0.1);
        Assert.True(dc[1] > plain[1]);
        Assert.Equal(1.0, dc.Sum(), 9);
    }

    [Fact]
    public void AverageTeams_GetLeagueAverageLambdas()
    {
        var service = new PoissonService(-0.1);
        var input = new TeamStrengthInput(1.5, 1.2, 1.2, 1.5, 1.5, 1.2, "season", 10);
        var result = service.Calculate(input)!;

        Assert.Equal(1.5, result.LambdaHome, 3);
        Assert.Equal(1.2, result.LambdaAway, 3);
        Assert.True(result.Probability.Home > result.Probability.Away, "Hemmaplansfördel via ligasnittet");
    }

    [Fact]
    public void StrongerAttack_RaisesLambda()
    {
        var service = new PoissonService(-0.1);
        var average = service.Calculate(new TeamStrengthInput(1.5, 1.2, 1.2, 1.5, 1.5, 1.2, "season", 10))!;
        var strong = service.Calculate(new TeamStrengthInput(2.4, 0.8, 1.2, 1.5, 1.5, 1.2, "season", 10))!;

        Assert.True(strong.LambdaHome > average.LambdaHome);
        Assert.True(strong.LambdaAway < average.LambdaAway);
        Assert.True(strong.Probability.Home > average.Probability.Home);
    }

    [Fact]
    public void MissingInput_ReturnsNull()
    {
        var service = new PoissonService(-0.1);
        Assert.Null(service.Calculate(null));
        Assert.Null(service.Calculate(new TeamStrengthInput(0, 1, 1, 1, 1.5, 1.2, "goals", 1)));
    }
}

public class StrengthEstimatorTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NoData_ReturnsNull()
    {
        Assert.Null(StrengthEstimator.Estimate([], null, [], null, 1.5, 1.2, Now));
    }

    [Fact]
    public void ShrinksSmallSamplesTowardLeagueAverage()
    {
        // Ett lag som gjort 5 mål i sin enda hemmamatch ska inte skattas till 5 mål/match
        var home = new List<RecentMatch> { new(Now.AddDays(-7), true, 5, 0, null, null) };
        var away = new List<RecentMatch> { new(Now.AddDays(-7), false, 1, 1, null, null) };

        var s = StrengthEstimator.Estimate(home, null, away, null, 1.5, 1.2, Now)!;

        Assert.InRange(s.HomeScored, 1.5, 3.0);
        Assert.Equal("goals", s.DataSource);
    }

    [Fact]
    public void PrefersXgWhenAvailable()
    {
        var home = new List<RecentMatch> { new(Now.AddDays(-3), true, 0, 0, 2.5, 0.4) };
        var away = new List<RecentMatch> { new(Now.AddDays(-3), false, 0, 0, 0.6, 1.9) };

        var s = StrengthEstimator.Estimate(home, null, away, null, 1.5, 1.2, Now)!;

        Assert.True(s.HomeScored > 1.5, "0 mål men 2.5 xG ska dra upp skattningen");
        Assert.Contains("xg", s.DataSource);
    }

    [Fact]
    public void SeasonSplitIsUsed()
    {
        var homeStanding = new TeamStanding(1, new VenueRecord(10, 30, 5), new VenueRecord(10, 20, 10));
        var awayStanding = new TeamStanding(18, new VenueRecord(10, 10, 20), new VenueRecord(10, 6, 25));

        var s = StrengthEstimator.Estimate([], homeStanding, [], awayStanding, 1.5, 1.2, Now)!;

        Assert.True(s.HomeScored > 2.0);
        Assert.True(s.AwayConceded > 2.0);
        Assert.Equal("season", s.DataSource);
    }
}

public class FootballParsingTests
{
    [Fact]
    public void ParseFixtureXg_ReadsExpectedGoalsForBothTeams()
    {
        var json = JsonNode.Parse("""
        { "response": [
          { "team": { "id": 40 }, "statistics": [ { "type": "Shots on Goal", "value": 6 }, { "type": "expected_goals", "value": "1.87" } ] },
          { "team": { "id": 50 }, "statistics": [ { "type": "expected_goals", "value": 0.42 } ] }
        ] }
        """);

        var xg = FootballStatsService.ParseFixtureXg(json)!;
        Assert.Equal(1.87, xg[40], 6);
        Assert.Equal(0.42, xg[50], 6);
    }

    [Fact]
    public void ParseFixtureXg_MissingXg_ReturnsNull()
    {
        var json = JsonNode.Parse("""
        { "response": [
          { "team": { "id": 40 }, "statistics": [ { "type": "Shots on Goal", "value": 6 } ] },
          { "team": { "id": 50 }, "statistics": [ { "type": "Shots on Goal", "value": 2 } ] }
        ] }
        """);
        Assert.Null(FootballStatsService.ParseFixtureXg(json));
    }

    [Fact]
    public void ParseStandings_ComputesLeagueAverages()
    {
        var json = JsonNode.Parse("""
        { "response": [ { "league": { "standings": [ [
          { "rank": 1, "team": { "id": 1 }, "home": { "played": 6, "goals": { "for": 12, "against": 3 } }, "away": { "played": 6, "goals": { "for": 8, "against": 6 } } },
          { "rank": 2, "team": { "id": 2 }, "home": { "played": 6, "goals": { "for": 6, "against": 9 } }, "away": { "played": 6, "goals": { "for": 4, "against": 12 } } }
        ] ] } } ] }
        """);

        var table = FootballStatsService.ParseStandings(json)!;
        Assert.Equal(2, table.Teams.Count);
        Assert.Equal(18.0 / 12, table.HomeGoalsAvg, 6);
        Assert.Equal(12.0 / 12, table.AwayGoalsAvg, 6);
        Assert.Equal(6, table.Teams[1].Home.Played);
    }

    [Theory]
    [InlineData("Arsenal", "Arsenal W")]
    [InlineData("Arsenal", "Arsenal U21")]
    [InlineData("Newcastle United", "Newcastle United Jets")]
    public void TeamSearch_PrefersFirstTeam(string query, string worse)
    {
        Assert.True(FootballStatsService.ScoreTeamCandidate(query, query, false) >
                    FootballStatsService.ScoreTeamCandidate(query, worse, false));
    }
}

public class ClaudeAdjustmentTests
{
    [Fact]
    public void CleanAdjustment_CentersAndScalesDown()
    {
        var adj = AnalysisService.CleanAdjustment([12, 0, 0], 5);
        Assert.Equal(5, adj.Home, 6);              // 8 / −4 / −4 skalas till 5 / −2,5 / −2,5
        Assert.Equal(-2.5, adj.Draw, 6);
        Assert.Equal(-2.5, adj.Away, 6);
    }

    [Fact]
    public void CleanAdjustment_ZeroStaysZero()
    {
        var adj = AnalysisService.CleanAdjustment([0, 0, 0], 5);
        Assert.Equal(0, adj.Home + adj.Draw + adj.Away, 9);
    }
}

public class WinProbabilityTests
{
    private static OddsetSelection Pick(string kind, decimal odds, double probability, double ev) =>
        new("1", "Marknad", "Lag", kind, odds, probability, null, probability, ev);

    [Fact]
    public void MoneyBackOnDraw_CountsOnlyTheWin() =>
        // Vinst 50 %, oavgjort 27 %, odds 1,42
        Assert.Equal(0.5, OddsetService.WinProbability(Pick("dnb", 1.42m, 0.77, 0.5 * 1.42 + 0.27 - 1)), 9);

    [Fact]
    public void OtherBets_KeepTheirProbability() =>
        Assert.Equal(0.6, OddsetService.WinProbability(Pick("result", 1.8m, 0.6, 0.08)));
}
