using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.Data;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

/// <summary>Kuponger som skrivs in för hand i Speldagboken.</summary>
public class ManualBetTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Yesterday = Now.AddHours(-21);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private readonly OddsetDiaryService _diary;

    public ManualBetTests()
    {
        var db = new PoolSpelDbContext(new DbContextOptionsBuilder<PoolSpelDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var config = new ConfigurationBuilder().Build();
        var client = new OddsApiClient(new HttpClient { BaseAddress = new Uri("http://fake.test/") }, config, NullLogger<OddsApiClient>.Instance);
        var sharp = new SharpOddsService(client, new MemoryCache(new MemoryCacheOptions()), config,
            NullLogger<SharpOddsService>.Instance, new Clock(), new OddsApiCredits());
        _diary = new OddsetDiaryService(db,
            new ClosingPriceService(db, sharp, config, new Clock(), NullLogger<ClosingPriceService>.Instance), new Clock());
    }

    private static SaveManualLeg Leg(string? result, decimal odds = 2.5m, DateTime? start = null, string home = "Arsenal") =>
        new(home, "Everton", "Över 2,5 mål", start ?? Yesterday, odds, result);

    private Task<OddsetBetDto> Save(int[] sizes, params SaveManualLeg[] legs) => SaveKey(Guid.NewGuid().ToString("N"), sizes, legs);

    private Task<OddsetBetDto> SaveKey(string key, int[] sizes, params SaveManualLeg[] legs) =>
        _diary.SaveManualAsync(new SaveManualBetRequest(key, "BetMGM", 100, [.. sizes], [.. legs]));

    [Fact]
    public async Task WonBet_IsSettledAtOnce_AndCountsInTheTotals()
    {
        var bet = await Save([1], Leg("won"));
        Assert.Equal((true, 250m, 150m, "betmgm", Yesterday), (bet.Settled, bet.Payout, bet.Net, bet.Bookmaker, bet.PlacedAt));

        var diary = await _diary.GetAsync();
        Assert.Equal((1, 100m, 250m, 150m), (diary.Summary.SettledBets, diary.Summary.Stake, diary.Summary.Payout, diary.Summary.Net));
    }

    [Fact]
    public async Task UnknownValues_AreLeftOut_OfChanceAndClosingValue()
    {
        var leg = (await Save([1], Leg("won"))).Legs.Single();
        Assert.Equal((null, ClosingLine.Manual, null), (leg.Probability, leg.ClosingStatus, leg.Clv));
        var c = (await _diary.GetAsync()).Summary.ClosingLine;
        Assert.Equal((null, 0, 0, 0, 0, 0), (c.Average, c.Count, c.Early, c.Missed, c.NotCovered, c.Pending));
    }

    [Fact]
    public async Task Singles_CountInSummary_BeforeTheWholeBetIsSettled()
    {
        var bet = await Save([1], Leg("won"), Leg(null, 2m, home: "Leeds"));
        Assert.Equal((false, 100m, 250m), (bet.Settled, bet.DecidedStake, bet.PayoutSoFar));
        var s = (await _diary.GetAsync()).Summary;
        Assert.Equal((0, 100m, 250m, 150m), (s.SettledBets, s.Stake, s.Payout, s.Net));
        Assert.Equal((1, 100m), (s.OpenBets, s.OpenStake));
    }

    [Fact]
    public async Task Combination_MultipliesOdds()
    {
        var bet = await Save([2], Leg("won"), Leg("won", 2m, home: "Leeds"));
        Assert.Equal((1, 500m), (bet.Rows, bet.Payout));
    }

    [Fact]
    public async Task OpenBet_CanBeSettledLater()
    {
        var bet = await Save([1], Leg(null));
        Assert.False(bet.Settled);
        var done = await _diary.SetResultsAsync(bet.Id, new([new(bet.Legs[0].Id, "lost")]));
        Assert.Equal(-100m, done!.Net);
    }

    [Fact]
    public async Task SameKeyTwice_GivesOneBet()
    {
        await SaveKey("a", [1], Leg("won"));
        await SaveKey("a", [1], Leg("won"));
        Assert.Single((await _diary.GetAsync()).Bets);
    }

    [Fact]
    public async Task FutureMatch_IsPlacedNow_AndCannotBeWonYet()
    {
        Assert.Equal(Now, (await Save([1], Leg(null, start: Now.AddDays(1)))).PlacedAt);
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([1], Leg("won", start: Now.AddDays(1))));
    }

    [Fact]
    public async Task BadInput_IsRejected()
    {
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([1]));
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([2], Leg("won")));
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([1], Leg("won", odds: 1m)));
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([1], Leg("won", home: " ")));
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([1], Leg("refund")));
        await Assert.ThrowsAsync<OddsetDiaryException>(() => Save([1], Leg("won", start: default(DateTime))));
        Assert.Empty((await _diary.GetAsync()).Bets);
    }
}
