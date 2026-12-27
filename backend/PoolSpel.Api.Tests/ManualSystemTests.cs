using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class ManualSystemTests
{
    private sealed class FakeApi : HttpMessageHandler
    {
        public string? Body = $$"""{"draw":{"drawEvents":[{{string.Join(",", Enumerable.Range(1, 13).Select(n =>
            $$"""{"eventNumber":{{n}},"match":{"participants":[{"type":"home","name":"H{{n}}"},{"type":"away","name":"B{{n}}"}]} }"""))}}]} }""";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(Body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
    }

    private readonly FakeApi _api = new();
    private readonly PoolSpelDbContext _db = new(new DbContextOptionsBuilder<PoolSpelDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ManualSystemService _manual;
    private readonly RoundEntity _round = new()
        { DrawNumber = "2636", GameType = "europatipset", RoundDate = new DateTime(2026, 12, 27, 13, 59, 0, DateTimeKind.Utc) };

    public ManualSystemTests()
    {
        var client = new SvenskaSpelClient(new HttpClient(_api) { BaseAddress = new Uri("http://test/") }, NullLogger<SvenskaSpelClient>.Instance);
        _manual = new ManualSystemService(_db,
            new DrawService(client, new MemoryCache(new MemoryCacheOptions()), NullLogger<DrawService>.Instance),
            new OutcomeService(_db, client, NullLogger<OutcomeService>.Instance), NullLogger<ManualSystemService>.Instance);
        _db.Rounds.Add(_round);
        _db.SaveChanges();
    }

    /// <summary>"1" i alla matcher utom de som anges.</summary>
    private ManualSystemRequest Request(params (int Nr, string Signs)[] others) => new(_round.Id, Enumerable.Range(1, 13)
        .Select(n => new ManualSelection(n, (others.FirstOrDefault(o => o.Nr == n).Signs ?? "1").Select(c => c.ToString()).ToList())).ToList());

    private void AddOutcome(params string[] signs)
    {
        _db.Outcomes.Add(new OutcomeEntity { RoundId = _round.Id, CorrectSignsJson = JsonSerializer.Serialize(signs),
            PrizeDistributionJson = """[{"name":"13 rätt","numberOfWinners":1,"winAmount":1000},{"name":"12 rätt","numberOfWinners":9,"winAmount":50}]""" });
        _db.SaveChanges();
    }

    [Fact]
    public async Task Save_IsPlayedWithTeamsRowsAndName()
    {
        var id = await _manual.SaveAsync(Request((2, "21X"), (5, "X1")));

        var s = await _db.Systems.SingleAsync();
        Assert.Equal((id, true, 6, 6m, "ET 27/12"), (s.Id, s.IsPlayed, s.TotalRows, s.CostSek, s.Name));
        var sel = JsonSerializer.Deserialize<List<MatchSelection>>(s.SelectionsJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(13, sel.Count);
        Assert.Equal(("H2", "B2", "1X2"), (sel[1].HomeTeam, sel[1].AwayTeam, string.Concat(sel[1].SelectedOutcomes)));
        Assert.Empty(_db.SystemResults);
    }

    [Fact]
    public async Task Save_SettlesAtOnceWhenTheResultIsKnown()
    {
        AddOutcome([.. Enumerable.Repeat("1", 12), "X"]);

        await _manual.SaveAsync(Request((13, "1X")));

        Assert.Equal(13, (await _db.SystemResults.SingleAsync()).CorrectCount);
        var overview = await new SavedSystemService(_db, new ConfigurationBuilder().Build(), NullLogger<SavedSystemService>.Instance).GetOverviewAsync();
        Assert.Equal((1050m, 1048m), (overview.Systems[0].PayoutSek, overview.Systems[0].NetSek));
        Assert.Equal(1048m, overview.Stats.NetSek);
    }

    [Fact]
    public async Task Save_WaitsWhenASignIsMissing()
    {
        AddOutcome([.. Enumerable.Repeat("1", 12), OutcomeParser.Missing]);
        await _manual.SaveAsync(Request());
        Assert.Empty(_db.SystemResults);
    }

    [Fact]
    public async Task Save_SameSignsMarksTheSavedSystemInsteadOfAddingOne()
    {
        var id = await _manual.SaveAsync(Request((4, "1X")));
        (await _db.Systems.SingleAsync()).IsPlayed = false;
        await _db.SaveChangesAsync();

        Assert.Equal(id, await _manual.SaveAsync(Request((4, "X1"))));
        Assert.True((await _db.Systems.SingleAsync()).IsPlayed);
        Assert.NotEqual(id, await _manual.SaveAsync(Request((4, "12"))));
    }

    [Fact]
    public async Task Save_RejectsWhatCannotBeRight()
    {
        async Task Fails(ManualSystemRequest r, string part) =>
            Assert.Contains(part, (await Assert.ThrowsAsync<ArgumentException>(() => _manual.SaveAsync(r))).Message);

        await Fails(Request((7, "")), "match 7");
        await Fails(Request((7, "3")), "match 7");
        await Fails(new ManualSystemRequest(_round.Id, null), "match 1");
        await Fails(new ManualSystemRequest(999, null), "finns inte");
        await Fails(Request([.. Enumerable.Range(1, 13).Select(n => (n, "1X2"))]), "Högst");
        Assert.Empty(_db.Systems);
    }

    [Fact]
    public async Task Matches_UnknownRoundIsNullAndAForgottenDrawIsEmpty()
    {
        Assert.Null(await _manual.GetMatchesAsync(999));
        _api.Body = null;
        Assert.Empty((await _manual.GetMatchesAsync(_round.Id))!);
    }
}
