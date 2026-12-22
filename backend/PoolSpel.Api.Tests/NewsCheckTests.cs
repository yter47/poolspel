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
