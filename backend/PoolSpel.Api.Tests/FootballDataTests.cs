using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class FootballDataTests
{
    [Theory]
    [InlineData("Nottingham", "Nott'm Forest")]
    [InlineData("Manchester United", "Man United")]
    [InlineData("Atlético Madrid", "Ath Madrid")]
    [InlineData("Sheffield Wednesday", "Sheffield Weds")]
    [InlineData("West Bromwich", "West Brom")]
    [InlineData("S.C. Braga", "Sp Braga")]
    [InlineData("Club Brügge", "Club Brugge")]
    [InlineData("Malmö FF", "Malmo FF")]
    [InlineData("Peterborough", "Peterboro")]
    public void Team_names_match_their_football_data_spelling(string query, string expected)
    {
        var candidates = new[]
        {
            "Nott'm Forest", "Man United", "Man City", "Ath Madrid", "Ath Bilbao", "Sheffield Weds",
            "Sheffield United", "West Brom", "West Ham", "Sp Braga", "Sp Lisbon", "Club Brugge", "Cercle Brugge",
            "Malmo FF", "Peterboro", "Newcastle",
        };
        var best = candidates.MaxBy(c => TeamMatcher.Score(query, c));
        Assert.Equal(expected, best);
        Assert.True(TeamMatcher.Score(query, expected) >= 0.55);
    }

    [Fact]
    public void Generic_words_alone_do_not_match()
    {
        Assert.Equal(0, TeamMatcher.Score("Manchester United", "Sheffield United"));
        Assert.Equal(0, TeamMatcher.Score("Luton Town", "Ipswich Town"));
    }

    [Theory]
    [InlineData("Borussia Mönchengladbach", "Borussia Monchengladbach")]
    [InlineData("Borussia Monchengladbach", "Borussia Monchengladbach")]
    [InlineData("Nottingham", "Nottingham Forest")]
    public void Aliases_apply_to_both_names(string query, string candidate)
    {
        Assert.Equal(1.0, TeamMatcher.Score(query, candidate));
    }

    private const string MainCsv =
        "Div,Date,Time,HomeTeam,AwayTeam,FTHG,FTAG,FTR,HxG,AxG,HS,AS,HST,AST,HC,AC,HY,AY,HR,AR\n" +
        "E0,01/09/2026,15:00,Arsenal,Chelsea,2,1,H,1.8,0.9,15,8,6,3,7,4,1,2,0,1\n" +
        "E0,08/09/2026,15:00,Chelsea,Fulham,0,0,D,1.1,0.7,12,9,4,2,6,5,2,2,0,0\n" +
        "E0,15/09/2026,15:00,Fulham,Arsenal,1,3,A,0.8,2.4,7,18,2,8,3,9,3,1,0,0\n";

    [Fact]
    public void Parses_main_league_file_with_cards_as_yellow_plus_red()
    {
        var matches = FootballDataService.Parse(MainCsv, "E0", "2627");
        Assert.Equal(3, matches.Count);
        var m = matches[0];
        Assert.Equal(new DateTime(2026, 9, 1), m.Date);
        Assert.Equal(("Arsenal", "Chelsea", 2, 1), (m.Home, m.Away, m.HomeGoals, m.AwayGoals));
        Assert.Equal(1.8, m.HomeXg);
        Assert.Equal((6, 3), (m.HomeSot, m.AwaySot));
        Assert.Equal((7, 4), (m.HomeCorners, m.AwayCorners));
        Assert.Equal((1, 3), (m.HomeCards, m.AwayCards));
    }

    [Fact]
    public void Parses_extra_league_file_with_season_column()
    {
        const string csv =
            "Country,League,Season,Date,Time,Home,Away,HG,AG,Res\n" +
            "Sweden,Allsvenskan,2026,29/11/2026,14:00,Malmo FF,Hammarby,1,1,D\n";
        var m = Assert.Single(FootballDataService.Parse(csv, "SWE", null));
        Assert.Equal(("SWE", "2026", "Malmo FF"), (m.League, m.Season, m.Home));
        Assert.Null(m.HomeCorners);
    }

    [Fact]
    public void Standing_is_computed_from_results_before_the_match_day()
    {
        var matches = FootballDataService.Parse(MainCsv, "E0", "2627");
        var league = new FootballDataService.LeagueData("E0", "Premier League", "E", matches, []);
        var arsenal = FootballDataService.Standing(league, "Arsenal", new DateTime(2026, 9, 20), out var teams)!;
        Assert.Equal(3, teams);
        Assert.Equal(1, arsenal.Rank);
        Assert.Equal(new VenueRecord(1, 2, 1), arsenal.Home);
        Assert.Equal(new VenueRecord(1, 3, 1), arsenal.Away);

        // Matcher på eller efter matchdagen räknas inte
        var before = FootballDataService.Standing(league, "Fulham", new DateTime(2026, 9, 15), out _)!;
        Assert.Equal(new VenueRecord(0, 0, 0), before.Home);
    }

    [Fact]
    public void Season_code_follows_the_european_calendar()
    {
        Assert.Equal("2627", FootballDataService.SeasonCode(FootballDataService.SeasonStartYear(new DateTime(2026, 12, 20))));
        Assert.Equal("2526", FootballDataService.SeasonCode(FootballDataService.SeasonStartYear(new DateTime(2026, 3, 1))));
        Assert.Equal("E", FootballDataService.GroupOf("EC"));
        Assert.Equal("SC", FootballDataService.GroupOf("SC1"));
    }

    [Fact]
    public void Build_gives_strength_and_counts_from_league_history()
    {
        // 20 lag-par med samma mönster ger ligasnitt och lagindex
        var rows = new List<string> { "Div,Date,HomeTeam,AwayTeam,FTHG,FTAG,HxG,AxG,HST,AST,HC,AC,HY,AY,HR,AR" };
        string[] teams = ["Alpha", "Beta", "Gamma", "Delta"];
        var day = new DateTime(2026, 8, 10);
        for (int round = 0; round < 8; round++)
            for (int i = 0; i < teams.Length; i++)
                for (int j = 0; j < teams.Length; j++)
                {
                    if (i == j || (i + j + round) % 3 != 0) continue;
                    // Alpha tar många hörnor, Beta få
                    int hc = teams[i] == "Alpha" ? 9 : teams[i] == "Beta" ? 3 : 5;
                    int ac = teams[j] == "Alpha" ? 7 : teams[j] == "Beta" ? 2 : 4;
                    rows.Add($"E0,{day.AddDays(round * 7 + i).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)},{teams[i]},{teams[j]},1,1,1.3,1.1,4,3,{hc},{ac},2,2,0,0");
                }
        var matches = FootballDataService.Parse(string.Join('\n', rows), "E0", "2627");
        var db = FootballDataService.Db.Create([new("E0", "Premier League", "E", matches, [])]);

        Assert.Null(FootballDataService.Build(FootballDataService.Db.Create([]), "Alpha", "Beta", new DateTime(2026, 12, 1)));
        var stats = FootballDataService.Build(db, "Alpha FC", "Beta", new DateTime(2026, 12, 1))!;
        Assert.NotNull(stats);
        Assert.NotNull(stats.Strength);
        Assert.Equal(FootballDataService.SourceName, stats.Source);
        Assert.Null(stats.HomeInjuries);
        var corners = stats.Counts!.Corners!;
        Assert.True(corners.Home > corners.Away * 2, $"Alpha {corners.Home} mot Beta {corners.Away}");
        Assert.InRange(stats.Counts.Cards!.Total, 3, 5);
    }

    [Fact]
    public void Poisson_helpers_are_consistent()
    {
        Assert.Equal(1 - Math.Exp(-2), OddsetService.PoissonOver(2, 0.5), 6);
        double under = OddsetService.PoissonPmf(9.8, 9).Sum();
        Assert.Equal(1 - under, OddsetService.PoissonOver(9.8, 9.5), 6);

        var most = OddsetService.MostProbabilities(6, 4);
        Assert.Equal(1, most.Sum(), 6);
        Assert.True(most[0] > most[2]);
        var even = OddsetService.MostProbabilities(5, 5);
        Assert.Equal(even[0], even[2], 6);
    }

    [Fact]
    public void Negative_binomial_keeps_the_mean_and_widens_the_tails()
    {
        var nb = OddsetService.CountPmf(5, 10, 80);
        Assert.Equal(1, nb.Sum(), 6);
        Assert.Equal(5, nb.Select((p, k) => p * k).Sum(), 4);
        // Fler utfall långt från medelvärdet än Poisson
        Assert.True(OddsetService.CountOver(5, 8.5, 10) > OddsetService.CountOver(5, 8.5, null));
        Assert.True(OddsetService.CountOver(5, 1.5, 10) < OddsetService.CountOver(5, 1.5, null));
    }
}
