using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class LiveServiceTests
{
    private static readonly DateTime Close = new(2026, 12, 26, 14, 59, 0, DateTimeKind.Utc);

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; } = Close.AddMinutes(30);
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class FakeApi : HttpMessageHandler
    {
        public int Calls;
        public string? Body;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Body is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
        }
    }

    private readonly Clock _clock = new();
    private readonly FakeApi _api = new();
    private readonly PoolSpelDbContext _db = new(new DbContextOptionsBuilder<PoolSpelDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly LiveService _live;

    public LiveServiceTests() => _live = new LiveService(_db,
        new SvenskaSpelClient(new HttpClient(_api) { BaseAddress = new Uri("http://test/") }, NullLogger<SvenskaSpelClient>.Instance),
        new MemoryCache(new MemoryCacheOptions()), _clock, NullLogger<LiveService>.Instance);

    // -- Påhittade svar med samma fält som Svenska Spel --------------------------

    private static string Score(string type, int h, int a) => $$"""{"sportEventResultType":"{{type}}","home":"{{h}}","away":"{{a}}"}""";

    private static string Event(int nr, string status, string state, params string[] result) => $$"""
        {"eventNumber":{{nr}},"cancelled":false,"match":{"matchStart":"2026-12-26T16:00:00+01:00","status":"{{status}}",
         "sportEventStatus":"{{state}}","result":[{{string.Join(",", result)}}]} }
        """;

    private static string NotStarted(int nr) => Event(nr, "Inte startat", "NotStarted");
    private static string Playing(int nr, int h, int a) => Event(nr, "2:a halvlek", "InProgress", Score("Current", h, a), Score("Halftime", 0, 0));
    private static string Ended(int nr, int h, int a) => Event(nr, "Slut", "Ended", Score("Current", h, a), Score("Fulltime", h, a));
    private static string Draw(params string[] events) => $$"""{"draw":{"drawEvents":[{{string.Join(",", events)}}]} }""";

    private RoundEntity AddRound(DateTime close, string game = "stryktipset", string number = "4985")
    {
        var round = new RoundEntity { DrawNumber = number, GameType = game, RoundDate = close };
        _db.Rounds.Add(round);
        _db.SaveChanges();
        return round;
    }

    private void AddSystem(RoundEntity round, bool played, params string[] signs)
    {
        var selections = signs.Select((s, i) =>
            new MatchSelection(i + 1, "Hemma", "Borta", s.Select(c => c.ToString()).ToList(), s.Length > 1, false, 0.5, 1)).ToList();
        _db.Systems.Add(new SystemEntity
        {
            Round = round, Name = "S", TotalRows = 1, CostSek = 1, IsPlayed = played, CreatedAt = round.RoundDate!.Value.AddHours(-5),
            SelectionsJson = JsonSerializer.Serialize(selections, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
        });
        _db.SaveChanges();
    }

    // -- Tolkning ---------------------------------------------------------------

    private static LiveScore Parse(string ev) => LiveScoreParser.Parse(JsonNode.Parse(Draw(ev))!["draw"]!).Single();

    [Fact]
    public void Parser_TellsWaitingLiveAndFinishedApart()
    {
        Assert.Equal(("waiting", null), (Parse(NotStarted(1)).State, Parse(NotStarted(1)).Sign));
        Assert.Equal(("live", "2"), (Parse(Playing(1, 0, 1)).State, Parse(Playing(1, 0, 1)).Sign));
        Assert.Equal(("finished", "1"), (Parse(Ended(1, 2, 1)).State, Parse(Ended(1, 2, 1)).Sign));
        Assert.Equal(new DateTime(2026, 12, 26, 15, 0, 0), Parse(NotStarted(1)).Start);
    }

    [Fact]
    public void Parser_CountsOnlyOrdinaryTime_WhenFinished()
    {
        var m = Parse(Event(1, "Slut efter förlängning", "Ended", Score("Current", 2, 1), Score("Fulltime", 1, 1)));
        Assert.Equal("X", m.Sign);
        Assert.Null(Parse(Event(1, "Slut", "Ended", Score("Current", 2, 1))).Sign);
    }

    [Fact]
    public void Parser_PostponedMatch_HasNoSign()
    {
        var m = Parse(Event(1, "Uppskjuten", "Postponed"));
        Assert.Equal(("waiting", "Uppskjuten", null), (m.State, m.Status, m.Sign));
    }

    // -- Kupongen ---------------------------------------------------------------

    [Fact]
    public async Task Coupon_CountsCorrectNow_AndMaxPossible()
    {
        AddSystem(AddRound(Close), true, "1", "1X", "2", "1", "X");
        //            rätt, slut    rätt, pågår      fel, pågår       fel, slut      väntar
        _api.Body = Draw(Ended(1, 1, 0), Playing(2, 1, 1), Playing(3, 1, 0), Ended(4, 0, 1), NotStarted(5));
        var c = Assert.Single(await _live.GetCouponsAsync());
        Assert.Equal((2, 4, 4, 2, false), (c.CorrectNow, c.MaxPossible, c.Started, c.Finished, c.Stale));
    }

    [Fact]
    public async Task OnlyPlayedSystems_InClosedRounds_AreShown()
    {
        _api.Body = Draw(NotStarted(1));
        AddSystem(AddRound(Close), false, "1");
        AddSystem(AddRound(_clock.Now.AddHours(1), number: "4986"), true, "1");
        AddSystem(AddRound(_clock.Now.AddDays(-5), number: "4980"), true, "1");
        Assert.Empty(await _live.GetCouponsAsync());
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task Scores_AreFetchedAtMostOncePerMinute_ForAllCoupons()
    {
        var round = AddRound(Close);
        AddSystem(round, true, "1");
        AddSystem(round, true, "2");
        _api.Body = Draw(Playing(1, 1, 0));
        Assert.Equal(2, (await _live.GetCouponsAsync()).Count);
        await _live.GetCouponsAsync();
        Assert.Equal(1, _api.Calls);
        _clock.Now = _clock.Now.AddSeconds(60);
        await _live.GetCouponsAsync();
        Assert.Equal(2, _api.Calls);
    }

    [Fact]
    public async Task FailedFetch_KeepsLastScore_AndSaysSo()
    {
        AddSystem(AddRound(Close), true, "1");
        var first = _clock.Now;
        _api.Body = Draw(Playing(1, 1, 0));
        await _live.GetCouponsAsync();
        _api.Body = null;
        _clock.Now = first.AddMinutes(2);
        var c = Assert.Single(await _live.GetCouponsAsync());
        Assert.Equal((1, true, first), (c.CorrectNow, c.Stale, c.FetchedAt));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<html>fel</html>")]
    [InlineData("""{"draw":null}""")]
    public async Task NoScoreAtAll_StillShowsTheCoupon(string? body)
    {
        AddSystem(AddRound(Close), true, "1", "X");
        _api.Body = body;
        var c = Assert.Single(await _live.GetCouponsAsync());
        Assert.Equal((0, 2, true, null), (c.CorrectNow, c.MaxPossible, c.Stale, c.FetchedAt));
    }

    [Fact]
    public async Task FinishedCoupon_StaysForADay()
    {
        AddSystem(AddRound(Close), true, "1");
        _api.Body = Draw(Ended(1, 1, 0));
        _clock.Now = Close.AddHours(20);
        Assert.Single(await _live.GetCouponsAsync());
        _clock.Now = Close.AddHours(26);
        Assert.Empty(await _live.GetCouponsAsync());
    }

    // -- Kvar att göra ------------------------------------------------------------

    private async Task<string[]> Todo() => (await _live.GetTodoAsync()).Select(t => $"{t.Kind}:{t.DrawNumber}:{t.Count}").ToArray();

    [Fact]
    public async Task ClosingRound_IsRemindedOnlyForGamesInUse_AndUntilPlayed()
    {
        AddSystem(AddRound(Close.AddDays(-7), number: "4984"), true, "1");
        var round = AddRound(_clock.Now.AddHours(3), number: "4986");
        AddRound(_clock.Now.AddHours(3), "europatipset", "2636");
        AddRound(_clock.Now.AddDays(3), number: "4987");
        Assert.Equal(["closing:4986:0"], await Todo());
        AddSystem(round, true, "1");
        Assert.Empty(await Todo());
    }

    [Fact]
    public async Task ClosedRound_WithOnlyUnmarkedSystems_IsAskedAbout()
    {
        var round = AddRound(Close);
        AddRound(Close, "europatipset", "2635");   // inget sparat, inget att fråga om
        AddSystem(round, false, "1");
        AddSystem(round, false, "2");
        Assert.Equal(["unmarked:4985:2"], await Todo());
        _clock.Now = Close.AddDays(4);
        Assert.Empty(await Todo());
    }

    [Fact]
    public async Task DiaryBets_WaitForResult_OnlyWhenItStillMatters()
    {
        OddsetBetLegEntity Leg(string? result, double hoursAgo) => new() { Result = result, Start = _clock.Now.AddHours(-hoursAgo), Odds = 2 };
        _db.OddsetBets.AddRange(
            new OddsetBetEntity { ClientKey = "a", StakePerRow = 1, Sizes = "1", Legs = [Leg(null, 3)] },
            new OddsetBetEntity { ClientKey = "b", StakePerRow = 1, Sizes = "1", Legs = [Leg(null, 1)] },                  // pågår
            new OddsetBetEntity { ClientKey = "c", StakePerRow = 1, Sizes = "2", Legs = [Leg("lost", 5), Leg(null, 3)] }); // redan förlorad
        _db.SaveChanges();
        Assert.Equal(["results::1"], await Todo());
    }
}
