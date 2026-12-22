using System.Text.Json.Nodes;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class SnapshotPlannerTests
{
    private static readonly DateTime Close = new(2026, 12, 26, 14, 59, 0, DateTimeKind.Utc);
    private static DateTime Before(double hours) => Close.AddHours(-hours);

    [Theory]
    [InlineData(100, null, true)]     // första gången omgången syns
    [InlineData(30, 100.0, false)]    // inget steg passerat
    [InlineData(23, 100.0, true)]     // 24 timmar passerat
    [InlineData(10, 23.0, false)]
    [InlineData(0.5, 23.0, true)]     // sov förbi både 3 timmar och 45 minuter
    [InlineData(0.4, 0.5, false)]     // en bild räcker för båda
    [InlineData(0.1, 0.5, true)]      // 10 minuter
    [InlineData(0.05, 0.1, false)]
    [InlineData(0, 0.5, false)]       // spelstopp
    [InlineData(-1, null, false)]     // aldrig efter spelstopp
    public void Snapshot_is_due_once_per_passed_stage(double hoursLeft, double? latestHoursLeft, bool due) =>
        Assert.Equal(due, SnapshotPlanner.IsDue(Close, latestHoursLeft is { } h ? Before(h) : null, Before(hoursLeft)));

    [Fact]
    public void Next_check_is_the_nearest_stage_of_all_open_rounds_but_at_most_a_day_away()
    {
        Assert.Equal(Before(76), SnapshotPlanner.NextCheck([Close], Before(100)));
        Assert.Equal(Before(24), SnapshotPlanner.NextCheck([Close], Before(30)));
        Assert.Equal(Before(3), SnapshotPlanner.NextCheck([Close.AddDays(3), Close], Before(20)));
        Assert.Equal(Before(88), SnapshotPlanner.NextCheck([], Before(100)));
    }

    [Fact]
    public void Restart_waits_for_the_next_stage_when_the_round_is_already_saved()
    {
        Assert.Equal(Before(24), SnapshotPlanner.FirstCheck([new(new("4985", Close), Before(30))], Before(28)));
        Assert.True(SnapshotPlanner.FirstCheck([new(new("4985", Close), Before(30))], Before(10)) <= Before(10));
        Assert.Equal(Before(28), SnapshotPlanner.FirstCheck([], Before(28)));
    }

    private static JsonNode Draw(string state = "Open", string distributionDate = "2026-12-26T15:40:00+01:00") => JsonNode.Parse("""
        {"drawNumber":4985,"drawState":"STATE","regCloseTime":"2026-12-26T15:59:00+01:00",
         "drawEvents":[{"eventNumber":1,"svenskaFolket":{"one":"60","date":"DATE"}},{"eventNumber":2,"svenskaFolket":null}]}
        """.Replace("STATE", state).Replace("DATE", distributionDate))!;

    [Fact]
    public void Open_draw_before_close_is_read() =>
        Assert.Equal(new OpenDraw("4985", Close), SnapshotPlanner.ReadOpenDraw(Draw(), Before(0.1)));

    [Fact]
    public void Answer_that_may_be_from_after_close_is_rejected()
    {
        Assert.Null(SnapshotPlanner.ReadOpenDraw(Draw(), Close));
        // Datorns klocka går efter: källan avslöjar att spelet redan har stängt
        Assert.Null(SnapshotPlanner.ReadOpenDraw(Draw(state: "Finalized"), Before(0.1)));
        Assert.Null(SnapshotPlanner.ReadOpenDraw(Draw(distributionDate: "2026-12-26T16:00:00.064+01:00"), Before(0.1)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"drawNumber":1,"drawState":"Open","regCloseTime":"snart","drawEvents":[{}]}""")]
    [InlineData("""{"drawNumber":1,"drawState":"Open","regCloseTime":"2026-12-26T15:59:00+01:00","drawEvents":[]}""")]
    public void Unexpected_draw_is_skipped(string json) =>
        Assert.Null(SnapshotPlanner.ReadOpenDraw(JsonNode.Parse(json), Before(1)));
}
