using System.Globalization;
using System.Text.Json.Nodes;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class SharpOddsTests
{
    private static readonly DateTime Kickoff = new(2026, 12, 26, 15, 0, 0, DateTimeKind.Utc);

    private static JsonNode Event(string home, string away, DateTime start, string bookmakers) => JsonNode.Parse($$"""
        { "home_team": "{{home}}", "away_team": "{{away}}", "commence_time": "{{start:yyyy-MM-ddTHH:mm:ssZ}}",
          "bookmakers": [{{bookmakers}}] }
        """)!;

    private static string Book(string key, string markets) =>
        $$"""{ "key": "{{key}}", "last_update": "2026-12-26T12:00:00Z", "markets": [{{markets}}] }""";

    private static string H2H(string key, string home, string away, double h, double d, double a) =>
        string.Create(CultureInfo.InvariantCulture, $$"""{ "key": "{{key}}", "outcomes": [ { "name": "{{home}}", "price": {{h}} }, { "name": "Draw", "price": {{d}} }, { "name": "{{away}}", "price": {{a}} } ] }""");

    private static string Totals(double line, double over, double under) =>
        string.Create(CultureInfo.InvariantCulture, $$"""{ "key": "totals", "outcomes": [ { "name": "Over", "point": {{line}}, "price": {{over}} }, { "name": "Under", "point": {{line}}, "price": {{under}} } ] }""");

    [Fact]
    public void ExchangeFair_UsesMidpointAndSumsToOne()
    {
        var fair = SharpOddsService.ExchangeFair([2.0, 3.5, 4.0], [2.02, 3.6, 4.1])!;
        Assert.Equal(1, fair.Sum(), 6);
        Assert.InRange(fair[0], 0.48, 0.51);
    }

    [Fact]
    public void ExchangeFair_RejectsThinMarket()
    {
        Assert.Null(SharpOddsService.ExchangeFair([2.0, 3.5, 4.0], [2.6, 3.6, 4.1]));
    }

    [Fact]
    public void Prices_PrefersLiquidBetfair_AndReadsHalfLineTotals()
    {
        var ev = Event("Arsenal", "Manchester United", Kickoff,
            Book("betfair_ex_eu", H2H("h2h", "Arsenal", "Manchester United", 1.40, 5.9, 8.0) + "," +
                                  H2H("h2h_lay", "Arsenal", "Manchester United", 1.41, 6.0, 8.4)) + "," +
            Book("pinnacle", H2H("h2h", "Arsenal", "Manchester United", 1.38, 5.57, 7.65) + "," + Totals(3.25, 1.98, 1.93)) + "," +
            Book("matchbook", Totals(2.5, 1.85, 2.14)));

        var p = SharpOddsService.Prices(ev, Kickoff)!;
        Assert.Equal("Betfair-börsen", p.Source);
        Assert.Equal(1, p.OneXTwo!.Sum(), 6);
        Assert.InRange(p.OneXTwo[0], 0.69, 0.73);
        Assert.False(p.OverByLine.ContainsKey(3.25));   // asiatisk linje finns inte hos Oddset
        Assert.InRange(p.OverByLine[2.5], 0.50, 0.56);
    }

    [Fact]
    public void Prices_FallsBackToPinnacle_WhenExchangeIsThin()
    {
        var ev = Event("Hull", "Liverpool", Kickoff,
            Book("betfair_ex_eu", H2H("h2h", "Hull", "Liverpool", 5.0, 4.0, 1.6) + "," +
                                  H2H("h2h_lay", "Hull", "Liverpool", 7.0, 4.1, 1.62)) + "," +
            Book("pinnacle", H2H("h2h", "Hull", "Liverpool", 5.5, 4.3, 1.62)));
        var p = SharpOddsService.Prices(ev, Kickoff)!;
        Assert.Equal("Pinnacle", p.Source);
        Assert.Equal(1, p.OneXTwo!.Sum(), 6);
    }

    [Fact]
    public void FindEvent_MatchesNamesAndKickoff()
    {
        var events = new[]
        {
            Event("Brighton and Hove Albion", "Ipswich Town", Kickoff, ""),
            Event("Manchester United", "Newcastle United", Kickoff, ""),
            Event("Manchester City", "Leeds United", Kickoff.AddDays(7), ""),
        };
        Assert.Equal("Brighton and Hove Albion",
            SharpOddsService.FindEvent(events, "Brighton & Hove Albion", "Ipswich Town", Kickoff)?["home_team"]?.GetValue<string>());
        Assert.Equal("Manchester United",
            SharpOddsService.FindEvent(events, "Manchester United", "Newcastle United", Kickoff)?["home_team"]?.GetValue<string>());
        Assert.Null(SharpOddsService.FindEvent(events, "Manchester City", "Leeds United", Kickoff));   // fel dag
    }
}
