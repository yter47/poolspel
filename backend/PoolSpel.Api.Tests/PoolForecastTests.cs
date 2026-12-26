using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class TurnoverForecastTests
{
    private static readonly DateTime Sunday = new(2026, 12, 27, 13, 59, 0, DateTimeKind.Utc);
    private static readonly PayoutRules Europa = PayoutRules.For("europatipset", new ConfigurationBuilder().Build());

    private static PastDraw Past(int number, double turnover, DateTime? close = null, params int[] unpaid) =>
        new("europatipset", number, close ?? Sunday.AddDays(-7), turnover, [.. unpaid]);

    [Fact]
    public void Median_of_the_six_latest_rounds()
    {
        var past = new[] { 90.0, 10, 50, 20, 40, 30, 1000 }.Select((t, i) => Past(100 - i, t)).ToList();
        Assert.Equal(35, TurnoverForecast.Expected("europatipset", Sunday, past));
    }

    [Fact]
    public void Europatipset_compares_weekends_with_weekends_but_stryktipset_uses_all_days()
    {
        var past = Enumerable.Range(0, 6)
            .Select(i => Past(100 - i, i % 2 == 0 ? 10 : 5, i % 2 == 0 ? Sunday.AddDays(-7) : Sunday.AddDays(-4)))
            .ToList();
        Assert.Equal(10, TurnoverForecast.Expected("europatipset", Sunday, past));
        Assert.Equal(5, TurnoverForecast.Expected("europatipset", Sunday.AddDays(3), past));
        Assert.Equal(7.5, TurnoverForecast.Expected("stryktipset", Sunday, past));
    }

    [Fact]
    public void Too_few_rounds_give_no_forecast() =>
        Assert.Null(TurnoverForecast.Expected("europatipset", Sunday, [Past(1, 10), Past(2, 10)]));

    [Fact]
    public void Rollover_matches_what_was_paid_in_a_real_round()
    {
        // 2632 hade ingen med 13 rätt. I 2633 var potten för 13 rätt 1 574 071 kr större än dess egen omsättning gav.
        var past = new List<PastDraw> { Past(2632, 6_209_403, null, 13) };
        Assert.InRange(TurnoverForecast.Rollover(2633, past, Europa)!.Value, 1_574_000, 1_574_200);
    }

    [Fact]
    public void Rollover_follows_along_until_someone_has_all_correct()
    {
        var past = new List<PastDraw> { Past(9, 1000, null, 13), Past(8, 1000, null, 13, 10), Past(7, 1000, null, 10), Past(6, 1000, null, 13) };
        // 9: 13 rätt, 8: 13 och 10 rätt, 7: 10 rätt. Där fanns en vinnare, så 6 räknas inte.
        Assert.Equal(650 * (0.39 + 0.39 + 0.25 + 0.25), TurnoverForecast.Rollover(10, past, Europa)!.Value, 6);
    }

    [Fact]
    public void Rollover_is_unknown_until_the_previous_round_is_settled()
    {
        Assert.Null(TurnoverForecast.Rollover(10, [Past(8, 1000, null, 13)], Europa));
        Assert.Equal(0, TurnoverForecast.Rollover(10, [Past(9, 1000)], Europa));
    }

    [Theory]
    [InlineData(2_400_000, true)]
    [InlineData(2_500_000, false)]
    public void Figures_are_hidden_until_a_quarter_is_in(double current, bool early) =>
        Assert.Equal(early, new PoolForecast(current, 10_000_000, 0, 0.23).IsEarly);
}

public class PoolForecastServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("poolspel-test-").FullName;
    private readonly List<string> _calls = [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Env(string root) : IWebHostEnvironment
    {
        public string ContentRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = null!;
        public IFileProvider WebRootFileProvider { get; set; } = null!;
    }

    private sealed class Api(List<string> calls, Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond(int.Parse(request.RequestUri.Segments[^2].TrimEnd('/'))));
        }
    }

    /// <summary>Varje instans har en egen fil, så att det delade minnet inte läcker mellan testerna.</summary>
    private PoolForecastService Service(Func<int, HttpResponseMessage> respond, string file = "omgangar.jsonl") => new(
        new SvenskaSpelClient(new HttpClient(new Api(_calls, respond)) { BaseAddress = new Uri("http://test/") },
            NullLogger<SvenskaSpelClient>.Instance),
        new MemoryCache(new MemoryCacheOptions()),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Payout:HistoryPath"] = file }).Build(),
        new Env(_root), NullLogger<PoolForecastService>.Instance);

    private static string ResultJson(string turnover = "20000000,00", string top = "5000,00", string low = "20,00") => $$"""
        {"result":{"regCloseTime":"2026-12-19T15:59:00+01:00","currentNetSale":"{{turnover}}","events":[],
         "distribution":[{"name":"13 rätt","winners":1,"amount":"{{top}}"},{"name":"12 rätt","winners":1,"amount":"500,00"},
          {"name":"11 rätt","winners":1,"amount":"50,00"},{"name":"10 rätt","winners":1,"amount":"{{low}}"}] } }
        """;

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Draw Open(int number) =>
        new($"{number}", "stryktipset", new DateTime(2026, 12, 26, 14, 59, 0, DateTimeKind.Utc), 0, [], Turnover: 8_000_000);

    [Fact]
    public async Task Fetches_each_settled_round_only_once()
    {
        var service = Service(n => Ok(ResultJson(top: n == 99 ? "0,00" : "5000,00")));

        var forecast = await service.GetAsync(Open(100));
        Assert.Equal(20_000_000, forecast.ExpectedTurnover);
        Assert.Equal(20_000_000 * 0.65 * 0.40, forecast.Rollover!.Value, 3);
        Assert.Equal(6, _calls.Count);

        await service.GetAsync(Open(100));
        Assert.Equal(6, _calls.Count);
        Assert.Equal(6, File.ReadAllLines(Path.Combine(_root, "omgangar.jsonl")).Length);

        // Efter en omstart läses filen, även om sista raden blev halvskriven
        File.Copy(Path.Combine(_root, "omgangar.jsonl"), Path.Combine(_root, "omstart.jsonl"));
        File.AppendAllText(Path.Combine(_root, "omstart.jsonl"), "{\"Game\":\"stry");
        Assert.Equal(20_000_000, (await Service(_ => throw new HttpRequestException(), "omstart.jsonl").GetAsync(Open(100))).ExpectedTurnover);
        Assert.Equal(6, _calls.Count);
    }

    [Fact]
    public async Task Unsettled_previous_round_leaves_rollover_unknown_and_is_not_asked_for_again_at_once()
    {
        var service = Service(n => n == 99 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(ResultJson()));

        var forecast = await service.GetAsync(Open(100));
        Assert.Null(forecast.Rollover);
        Assert.Equal(20_000_000, forecast.ExpectedTurnover);

        var before = _calls.Count;
        await service.GetAsync(Open(100));
        Assert.Equal(before, _calls.Count);
    }

    [Fact]
    public async Task No_network_gives_no_forecast_instead_of_an_error()
    {
        var forecast = await Service(_ => throw new HttpRequestException("nere")).GetAsync(Open(100));
        Assert.Null(forecast.ExpectedTurnover);
        Assert.Null(forecast.Rollover);
        Assert.Equal(8_000_000, forecast.CurrentTurnover);
        Assert.Single(_calls);
    }

    [Fact]
    public void Reads_unpaid_groups_and_rejects_rounds_without_amounts()
    {
        Assert.Equal([10], PoolForecastService.Read("stryktipset", 1, JsonNode.Parse(ResultJson(low: "0,00")))!.Unpaid);
        Assert.Null(PoolForecastService.Read("stryktipset", 1, JsonNode.Parse(ResultJson(low: ""))));
        Assert.Null(PoolForecastService.Read("stryktipset", 1, JsonNode.Parse("""{"result":{"events":[]}}""")));
        Assert.Null(PoolForecastService.Read("stryktipset", 1, null));
    }
}
