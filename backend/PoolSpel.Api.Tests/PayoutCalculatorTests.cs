using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class PayoutCalculatorTests
{
    private static readonly List<string> Signs = [.. Enumerable.Repeat("1", 13)];

    private static readonly List<PrizeDivisionDto> Prizes =
    [
        new("13 rätt", 77, 90187m),
        new("12 rätt", 2100, 612.50m),
        new("11 rätt", 25000, 41m),
        new("10 rätt", 85700, 0m),
    ];

    private static List<RowResultDto> Rows(params int[] correctCounts) =>
        correctCounts.Select((c, i) => new RowResultDto(i, [], c)).ToList();

    [Fact]
    public void Payout_sums_every_winning_row() =>
        Assert.Equal(90187m + 2 * 612.50m + 3 * 41m,
            PayoutCalculator.Payout(Signs, Prizes, Rows(13, 12, 12, 11, 11, 11, 10, 9, 0)));

    [Theory]
    [InlineData(9)]
    [InlineData(0)]
    [InlineData(10)]   // vinstgruppen har vinnare men för låg utdelning
    public void Settled_system_without_winnings_is_zero_and_not_unknown(int correct) =>
        Assert.Equal(0m, PayoutCalculator.Payout(Signs, Prizes, Rows(correct)));

    [Theory]
    [InlineData(13)]
    [InlineData(3)]
    public void Empty_prize_list_is_unknown(int correct) =>
        Assert.Null(PayoutCalculator.Payout(Signs, [], Rows(correct)));

    [Fact]
    public void Incomplete_or_missing_signs_are_unknown()
    {
        Assert.Null(PayoutCalculator.Payout([.. Signs.Take(12), "?"], Prizes, Rows(12)));
        Assert.Null(PayoutCalculator.Payout([], Prizes, Rows(12)));
    }

    [Fact]
    public void Missing_row_results_are_unknown()
    {
        Assert.Null(PayoutCalculator.Payout(Signs, Prizes, null));
        Assert.Null(PayoutCalculator.Payout(Signs, Prizes, []));
    }

    [Fact]
    public void Row_in_a_division_that_is_not_listed_is_unknown() =>
        Assert.Null(PayoutCalculator.Payout(Signs, [.. Prizes.Skip(1)], Rows(13, 12)));

    [Fact]
    public void Row_in_a_division_without_winners_is_unknown()
    {
        List<PrizeDivisionDto> noWinners = [new("13 rätt", 0, 0m), .. Prizes.Skip(1)];

        Assert.Null(PayoutCalculator.Payout(Signs, noWinners, Rows(13, 12)));
        Assert.Equal(612.50m, PayoutCalculator.Payout(Signs, noWinners, Rows(12)));
    }

    [Fact]
    public void Division_order_does_not_matter() =>
        Assert.Equal(41m, PayoutCalculator.Payout(Signs, [.. Prizes.AsEnumerable().Reverse()], Rows(11)));

    private static SystemOverviewDto System(decimal cost, bool played, decimal? payout, int? correct = null) =>
        new(1, "Test", (int)cost, cost, DateTime.UnixEpoch,
            new RoundDto(1, "4984", "stryktipset", null, "closed", DateTime.UnixEpoch),
            correct is { } c ? new SystemResultDto(1, c, 0, [], DateTime.UnixEpoch) : null,
            [], played, payout, payout - cost);

    [Fact]
    public void Stats_count_money_only_for_played_systems_with_known_payout()
    {
        var stats = PayoutCalculator.Stats(
        [
            System(100, played: true, payout: 250, correct: 12),
            System(64, played: true, payout: 0, correct: 8),
            System(48, played: true, payout: null),               // inte avgjord
            System(32, played: false, payout: 90187, correct: 13), // aldrig spelad
        ]);

        Assert.Equal(3, stats.PlayedSystems);
        Assert.Equal(2, stats.SettledPlayedSystems);
        Assert.Equal(212m, stats.PlayedCostSek);
        Assert.Equal(164m, stats.SettledCostSek);
        Assert.Equal(250m, stats.PayoutSek);
        Assert.Equal(86m, stats.NetSek);

        // Befintliga fält gäller fortfarande alla system
        Assert.Equal(13, stats.BestCorrectCount);
        Assert.Equal(11.0, stats.AverageCorrectCount, 9);
        Assert.Equal(244m, stats.TotalSpentSek);
        Assert.Equal(4, stats.TotalSystems);
    }

    [Fact]
    public void Stats_without_systems_are_zero() =>
        Assert.Equal(new OverviewStatsDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0), PayoutCalculator.Stats([]));
}
