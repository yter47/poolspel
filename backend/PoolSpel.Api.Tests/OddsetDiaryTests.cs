using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class OddsetSettlementTests
{
    private const string W = OddsetSettlement.Won, L = OddsetSettlement.Lost, V = OddsetSettlement.Void, R = OddsetSettlement.Refund;

    private static SettlementResult Settle(int[] sizes, decimal stake, params (decimal, string?)[] legs) =>
        OddsetSettlement.Settle(legs, sizes, stake);

    [Fact]
    public void Doubles_PayOnlyRowsWhereAllWon()
    {
        // Rader: 2·3 = 6, 2·4 (förlust), 3·4 (förlust)
        var s = Settle([2], 10, (2m, W), (3m, W), (4m, L));
        Assert.Equal((3, 30m, 60m, true), (s.Rows, s.TotalStake, s.PayoutSoFar, s.Settled));
    }

    [Fact]
    public void MixedSizes_SumAllRows()
    {
        // Singlar 20 + 30 + 0, dubblar 60, trippel 0
        var s = Settle([1, 2, 3], 10, (2m, W), (3m, W), (4m, L));
        Assert.Equal((7, 70m, 110m), (s.Rows, s.TotalStake, s.PayoutSoFar));
    }

    [Theory]
    [InlineData(V)]
    [InlineData(R)]
    public void VoidAndRefund_CountAsOddsOne(string result)
    {
        Assert.Equal(20m, Settle([2], 10, (2m, W), (3m, result)).PayoutSoFar);
        Assert.Equal(10m, Settle([1], 10, (3m, result)).PayoutSoFar);   // insatsen tillbaka
        Assert.Equal(0m, Settle([2], 10, (2m, L), (3m, result)).PayoutSoFar);
    }

    [Fact]
    public void Combination_IsSettledByFirstLoss_ButSystemIsNot()
    {
        Assert.True(Settle([3], 10, (2m, L), (3m, null), (4m, null)).Settled);
        var system = Settle([2], 10, (2m, L), (3m, W), (4m, null));
        Assert.Equal((false, 1, 0m), (system.Settled, system.UndecidedRows, system.PayoutSoFar));
    }

    [Fact]
    public void OpenBet_ReportsDecidedRows()
    {
        var s = Settle([1], 10, (2m, W), (3m, null));
        Assert.Equal((false, 1, 20m), (s.Settled, s.UndecidedRows, s.PayoutSoFar));
    }

    [Fact]
    public void EightMatchSystem_HasAllRows() =>
        Assert.Equal(255, Settle([1, 2, 3, 4, 5, 6, 7, 8], 1, Enumerable.Repeat((1.5m, (string?)W), 8).ToArray()).Rows);

    [Fact]
    public void Refund_IsOnlyForDrawNoBet()
    {
        Assert.True(OddsetSettlement.IsValid(R, "dnb"));
        Assert.False(OddsetSettlement.IsValid(R, "result"));
        Assert.True(OddsetSettlement.IsValid(V, "result"));
        Assert.False(OddsetSettlement.IsValid("half", "dnb"));
    }
}

public class SharpSelectionTests
{
    private static readonly DateTime At = new(2026, 12, 26, 14, 53, 0, DateTimeKind.Utc);
    private static readonly SharpPrices Prices = new("Betfair-börsen", At, [0.5, 0.3, 0.2],
        new Dictionary<double, double> { [2.5] = 0.55 },
        new Dictionary<double, (string, DateTime)> { [2.5] = ("Pinnacle", At.AddMinutes(-2)) });

    [Theory]
    [InlineData("1x2:1", 0.5)]
    [InlineData("1x2:X", 0.3)]
    [InlineData("dc:12", 0.7)]
    [InlineData("dc:X2", 0.5)]
    [InlineData("dnb:1", 0.5 / 0.7)]
    [InlineData("dnb:2", 0.2 / 0.7)]
    [InlineData("ou:over:2.5", 0.55)]
    [InlineData("ou:under:2.5", 0.45)]
    public void Fair_FollowsTheMarket(string key, double expected)
    {
        Assert.True(SharpSelection.IsValid(key));
        Assert.Equal(expected, SharpSelection.Fair(Prices, key)!.Probability, 6);
    }

    [Fact]
    public void DrawNoBet_FairOddsGivesZeroExpectedValue()
    {
        double odds = SharpSelection.Fair(Prices, "dnb:1")!.Odds;
        Assert.Equal(0, 0.5 * odds + 0.3 - 1, 9);   // vinst + insatsen tillbaka vid oavgjort
    }

    [Fact]
    public void Totals_KeepTheirOwnSourceAndTime()
    {
        var f = SharpSelection.Fair(Prices, SharpSelection.OverUnder(true, 2.5))!;
        Assert.Equal(("Pinnacle", At.AddMinutes(-2)), (f.Source, f.UpdatedAt));
        Assert.Equal("Betfair-börsen", SharpSelection.Fair(Prices, "1x2:1")!.Source);
    }

    [Theory]
    [InlineData("ou:over:3.5")]
    [InlineData(null)]
    public void MissingPrice_IsUnknown(string? key) => Assert.Null(SharpSelection.Fair(Prices, key));

    [Theory]
    [InlineData("ou:over:2.25")]
    [InlineData("ou:over:2,5")]
    [InlineData("ou:over")]
    [InlineData("btts:yes")]
    [InlineData("")]
    public void UnknownKeys_AreRejected(string key) => Assert.False(SharpSelection.IsValid(key));
}

public class ClosingLineTests
{
    private static readonly DateTime Start = new(2026, 12, 26, 15, 0, 0, DateTimeKind.Utc);

    private static OddsetBetLegEntity Leg(int? minutesBefore, string? key = "1x2:1", string path = "england/premier_league") => new()
    {
        LeaguePath = path, SharpKey = key, Start = Start, Odds = 2.1m,
        ClosingFairOdds = minutesBefore is null ? null : 2.0,
        ClosingAt = minutesBefore is { } m ? Start.AddMinutes(-m) : null,
    };

    [Fact]
    public void Value_IsOddsTakenAgainstFairOdds()
    {
        Assert.Equal(0.05, ClosingLine.Value(2.1m, 2.0), 9);
        Assert.Equal(-0.05, ClosingLine.Value(1.9m, 2.0), 9);
    }

    [Theory]
    [InlineData(7, ClosingLine.Closing)]
    [InlineData(15, ClosingLine.Closing)]
    [InlineData(16, ClosingLine.Early)]
    [InlineData(240, ClosingLine.Early)]
    [InlineData(null, ClosingLine.Missed)]
    [InlineData(0, ClosingLine.Missed)]    // liveodds är inte ett stängningspris
    [InlineData(-3, ClosingLine.Missed)]
    public void Status_AfterKickoff(int? minutesBefore, string expected) =>
        Assert.Equal(expected, ClosingLine.Status(Leg(minutesBefore), Start));

    [Fact]
    public void Status_ExplainsWhatTheSourceDoesNotCover()
    {
        Assert.Equal(ClosingLine.NoMarket, ClosingLine.Status(Leg(null, key: null), Start));
        Assert.Equal(ClosingLine.NoLeague, ClosingLine.Status(Leg(null, path: "finland/veikkausliiga"), Start));
        Assert.Equal(ClosingLine.Pending, ClosingLine.Status(Leg(7), Start.AddMinutes(-1)));
    }
}

public class SharpOddsFetchTests
{
    private const string Epl = "england/premier_league";

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeApi : HttpMessageHandler
    {
        public int Remaining = 400, OddsCalls, FreeCalls;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "[]";
        public bool Timeout;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            bool odds = request.RequestUri!.AbsolutePath.EndsWith("/odds");
            if (odds) OddsCalls++; else FreeCalls++;
            if (Timeout) throw new TaskCanceledException();
            if (odds && Status == HttpStatusCode.OK) Remaining -= 2;
            var res = new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
            res.Headers.Add("x-requests-remaining", Remaining.ToString());
            res.Headers.Add("x-requests-last", odds && Status == HttpStatusCode.OK ? "2" : "0");
            return Task.FromResult(res);
        }
    }

    private readonly Clock _clock = new();
    private readonly FakeApi _api = new();
    private readonly SharpOddsService _sharp;

    public SharpOddsFetchTests()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OddsApi:ApiKey"] = "test" }).Build();
        var client = new OddsApiClient(new HttpClient(_api) { BaseAddress = new Uri("http://fake.test/v4/") }, config,
            NullLogger<OddsApiClient>.Instance);
        _sharp = new SharpOddsService(client, new MemoryCache(new MemoryCacheOptions()), config,
            NullLogger<SharpOddsService>.Instance, _clock, new OddsApiCredits());
    }

    [Fact]
    public async Task Fetch_ReportsCostOnlyForRealCalls()
    {
        Assert.Null(_sharp.Peek(Epl));
        Assert.Equal(2, (await _sharp.FetchAsync(Epl)).Cost);
        Assert.Null((await _sharp.FetchAsync(Epl)).Cost);   // cachen
        Assert.NotNull(_sharp.Peek(Epl));
        Assert.Equal((1, 398), (_api.OddsCalls, _sharp.Status.Remaining));
    }

    [Fact]
    public async Task FailedFetch_IsNotRetriedAtOnce()
    {
        _api.Status = HttpStatusCode.InternalServerError;
        var (league, cost) = await _sharp.FetchAsync(Epl);
        Assert.Null(league);
        Assert.Equal(0, cost);
        Assert.Null((await _sharp.FetchAsync(Epl)).Cost);
        Assert.Equal(1, _api.OddsCalls);
    }

    [Fact]
    public async Task UnreadableAnswer_IsAFailureThatStillCosts()
    {
        _api.Body = "<html>fel</html>";
        var (league, cost) = await _sharp.FetchAsync(Epl);
        Assert.Null(league);
        Assert.Equal((2, 398), (cost, _sharp.Status.Remaining));
        Assert.Null((await _sharp.FetchAsync(Epl)).Cost);   // felcachen gäller
        Assert.Equal(1, _api.OddsCalls);
    }

    [Fact]
    public async Task Timeout_CountsAsFullCost()
    {
        _api.Timeout = true;
        Assert.Equal((null, 2), await _sharp.FetchAsync(Epl));
    }

    [Fact]
    public async Task Remaining_IsCheckedForFree_AtMostHourly()
    {
        Assert.Equal(400, await _sharp.CheckRemainingAsync());
        await _sharp.CheckRemainingAsync();
        Assert.Equal((0, 1), (_api.OddsCalls, _api.FreeCalls));
        _clock.Now += TimeSpan.FromMinutes(61);
        await _sharp.CheckRemainingAsync();
        Assert.Equal(2, _api.FreeCalls);
    }

    [Fact]
    public async Task LowCredits_BlockSearches_UntilTheQuotaIsReset()
    {
        _api.Remaining = 10;
        await _sharp.CheckRemainingAsync();
        Assert.Null((await _sharp.FetchAsync(Epl)).League);
        Assert.Equal(0, _api.OddsCalls);

        _api.Remaining = 500;   // ny månad, utan omstart av appen
        _clock.Now += TimeSpan.FromHours(2);
        Assert.NotNull((await _sharp.FetchAsync(Epl)).League);
    }
}
