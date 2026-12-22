using System.Text.Json.Nodes;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class OutcomeParserTests
{
    private static JsonNode Draw(string status, string results) => JsonNode.Parse("""
        {"drawEvents":[{"eventNumber":1,"match":{"status":"STATUS","result":[RESULTS],
          "participants":[{"type":"home","result":"1"},{"type":"away","result":"0"}]}}]}
        """.Replace("STATUS", status).Replace("RESULTS", results))!;

    private const string Current10 = """{"sportEventResultType":"Current","home":"1","away":"0"}""";
    private const string Fulltime11 = """{"sportEventResultType":"Fulltime","home":"1","away":"1"}""";

    [Theory]
    [InlineData("Inte startat")]
    [InlineData("Andra halvlek")]
    public void Score_in_a_match_that_is_not_finished_is_not_a_result(string status) =>
        Assert.Equal(["?"], OutcomeParser.SignsFromDraw(Draw(status, Current10)));

    [Theory]
    [InlineData("Slut")]
    [InlineData("Slut efter straffläggning")]
    public void Finished_match_uses_fulltime_and_not_current(string status) =>
        Assert.Equal(["X"], OutcomeParser.SignsFromDraw(Draw(status, Current10 + "," + Fulltime11)));

    [Fact]
    public void Finished_match_without_fulltime_score_is_missing() =>
        Assert.Equal(["?"], OutcomeParser.SignsFromDraw(Draw("Slut", Current10)));

    [Fact]
    public void Official_result_gives_signs_in_order_and_prizes()
    {
        // Samma form som draws/4984/result
        var result = JsonNode.Parse("""
            {"events":[{"eventNumber":2,"outcome":"X"},{"eventNumber":1,"outcome":"1"},{"eventNumber":3,"outcome":null}],
             "distribution":[{"winDiv":0,"winners":77,"amount":"90187,00","name":"13 rätt"},
                             {"winDiv":3,"winners":85700,"amount":"0,00","name":"10 rätt"}]}
            """)!;

        Assert.Equal(["1", "X", "?"], OutcomeParser.SignsFromResult(result));
        var prizes = OutcomeParser.Prizes(result);
        Assert.Equal(("13 rätt", 77, 90187m), (prizes[0].Name, prizes[0].NumberOfWinners, prizes[0].WinAmount));
        Assert.Equal(0m, prizes[1].WinAmount);
    }

    [Fact]
    public void Refetch_keeps_manual_signs_only_where_the_source_has_none() =>
        Assert.Equal(["1", "2", "?"], OutcomeParser.KeepKnownSigns(["1", "?", "?"], ["X", "2", "?"]));
}
