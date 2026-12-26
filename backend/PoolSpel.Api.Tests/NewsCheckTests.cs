using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class NewsCheckTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    private static NewsCheckBet Bet(long eventId, string selectionId) =>
        new(eventId, selectionId, "Getafe", "Levante", "La Liga", Now.AddHours(5), "Fulltid", "X – Oavgjort",
            3.35, 0.31, 0.31, 0.023);

    [Fact]
    public void Maps_ids_back_to_bets_and_keeps_only_web_sources()
    {
        var bets = new List<NewsCheckBet> { Bet(1, "a"), Bet(2, "b") };
        const string json = """
            {"verdicts":[
              {"id":"b2","verdict":"avoid","reason":"Målvakten avstängd.","source":"https://example.com/news"},
              {"id":"B1","verdict":"ok","reason":"Inga nyheter.","source":"javascript:alert(1)"}]}
            """;
        var result = NewsCheckService.Parse(json, bets, Now);

        Assert.Equal(2, result.Count);
        Assert.Equal(("ok", (string?)null), (result[0].Verdict, result[0].Source));
        Assert.Equal(("avoid", "https://example.com/news"), (result[1].Verdict, result[1].Source));
        Assert.Equal(2, result[1].EventId);
    }

    [Fact]
    public void Prompt_numbers_bets_the_same_way_as_parse_when_matches_are_interleaved()
    {
        // Listan är sorterad på värde, så två spel från samma match kan ha ett annat spel mellan sig
        List<NewsCheckBet> bets =
            [Bet(1, "a") with { Label = "första" }, Bet(2, "b") with { Label = "andra" }, Bet(1, "c") with { Label = "tredje" }];

        var lines = NewsCheckService.ResearchPrompt(bets).Split('\n');

        for (int i = 0; i < bets.Count; i++)
            Assert.Contains(bets[i].Label, Assert.Single(lines, l => l.Contains($"Spel b{i + 1}:")));
    }

    [Fact]
    public void Prompts_say_when_the_price_was_fetched_and_name_the_match_in_both_steps()
    {
        List<NewsCheckBet> bets = [Bet(1, "a") with { SharpUpdated = Now }, Bet(2, "b") with { SharpProbability = null }];

        var research = NewsCheckService.ResearchPrompt(bets);
        Assert.Contains("priset hämtat 2026-12-20 12:00 UTC", research);
        Assert.Contains("inget börspris", research);
        Assert.Contains("b2 | Getafe – Levante | Fulltid – X – Oavgjort", NewsCheckService.ConvertPrompt(bets, "anteckning"));
    }

    [Fact]
    public void Default_models_have_known_prices()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var claude = new PoolSpel.Api.HttpClients.ClaudeClient(config,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PoolSpel.Api.HttpClients.ClaudeClient>.Instance);

        Assert.Equal(6.0, NewsCheckService.TokenCost(claude.Model, 1_000_000, 100_000)!.Value, 6);
        Assert.Equal(3.0, NewsCheckService.TokenCost(claude.PickModel, 1_000_000, 100_000)!.Value, 6);
        Assert.Equal(0.15, NewsCheckService.TokenCost(claude.ExtractModel, 1_000_000, 100_000)!.Value, 6);
        Assert.Null(NewsCheckService.TokenCost("okänd", 1, 1));
    }

    [Fact]
    public void No_source_is_not_the_same_as_ok_or_unchecked()
    {
        const string json = """{"verdicts":[{"id":"b1","verdict":"no-source","reason":"Ingen källa om matchen.","source":""}]}""";
        Assert.Equal("no-source", Assert.Single(NewsCheckService.Parse(json, [Bet(1, "a")], Now)).Verdict);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("inte json")]
    [InlineData("""{"verdicts":[{"id":"b1","verdict":"kanske","reason":"?","source":""}]}""")]
    public void Missing_or_invalid_answers_become_unknown(string? json)
    {
        var result = NewsCheckService.Parse(json, [Bet(1, "a")], Now);
        Assert.Equal("unknown", Assert.Single(result).Verdict);
    }
}
