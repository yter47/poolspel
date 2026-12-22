using System.Net;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class SettlementPlannerTests
{
    private static readonly DateTime Close = new(2026, 12, 19, 14, 59, 0, DateTimeKind.Utc);
    private static readonly List<string> Signs = [.. Enumerable.Repeat("1", 13)];
    private static readonly List<PrizeDivisionDto> Prizes =
        [new("13 rätt", 0, 0m), new("12 rätt", 2, 500m), new("11 rätt", 9, 50m), new("10 rätt", 99, 0m)];

    [Fact]
    public void Round_is_complete_only_with_all_signs_and_all_amounts()
    {
        Assert.True(SettlementPlanner.IsComplete(Signs, Prizes));
        Assert.False(SettlementPlanner.IsComplete([], Prizes));
        Assert.False(SettlementPlanner.IsComplete([.. Signs.Take(12), "?"], Prizes));
        Assert.False(SettlementPlanner.IsComplete(Signs, []));
        Assert.False(SettlementPlanner.IsComplete(Signs, Prizes.Take(3).ToList()));
        Assert.False(SettlementPlanner.IsComplete(Signs, Prizes.Select(p => p with { WinAmount = 0m }).ToList()));
    }

    [Theory]
    [InlineData(null, 0, 8)]
    [InlineData(8.1, 1, 14)]
    [InlineData(30.0, 2, 48)]     // hoppar över steg som passerat
    [InlineData(1000.0, 1, 1024)] // hittad sent: några försök till, ett per dygn
    [InlineData(1024.0, 2, 1048)]
    [InlineData(1048.0, 3, null)] // ger upp
    [InlineData(336.1, 9, null)]
    public void Attempts_thin_out_and_end(double? lastHours, int attempts, int? expectedHours) =>
        Assert.Equal(
            expectedHours is { } e ? Close.AddHours(e) : null,
            SettlementPlanner.NextAttempt(Close, lastHours is { } l ? Close.AddHours(l) : null, attempts));

    [Fact]
    public void Retry_backs_off_to_an_hour_but_does_not_miss_an_important_time()
    {
        Assert.Equal(Close.AddMinutes(2), ApiFailure.RetryAt(Close, 1));
        Assert.Equal(Close.AddMinutes(8), ApiFailure.RetryAt(Close, 3));
        Assert.Equal(Close.AddHours(1), ApiFailure.RetryAt(Close, 500));
        Assert.Equal(Close.AddMinutes(20), ApiFailure.RetryAt(Close, 500, Close.AddMinutes(20)));
        Assert.Equal(Close.AddHours(1), ApiFailure.RetryAt(Close, 500, Close.AddMinutes(-20)));
    }

    [Fact]
    public void Failures_are_recognized_inside_the_service_error()
    {
        static Exception Wrapped(HttpStatusCode? status) =>
            new InvalidOperationException("Svenska Spels API svarade inte.", new HttpRequestException("fel", null, status));

        Assert.True(ApiFailure.IsOffline(Wrapped(null)));
        Assert.False(ApiFailure.IsOffline(Wrapped(HttpStatusCode.BadGateway)));
        Assert.True(ApiFailure.IsBlocked(Wrapped(HttpStatusCode.TooManyRequests)));
        Assert.False(ApiFailure.IsBlocked(Wrapped(HttpStatusCode.BadGateway)));
        // Så ser en timeout i HttpClient ut
        Assert.True(ApiFailure.IsOffline(new InvalidOperationException("fel", new TaskCanceledException("tid", new TimeoutException()))));
        Assert.False(ApiFailure.IsOffline(new InvalidOperationException("Omgången hittades inte")));
    }
}
