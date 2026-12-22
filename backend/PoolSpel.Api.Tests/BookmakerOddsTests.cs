using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

public class BookmakerOddsTests
{
    private static string Offers(params (long Event, long Outcome, int Odds)[] rows) => new JsonObject
    {
        ["betOffers"] = new JsonArray(rows.Select(r => (JsonNode)new JsonObject
        {
            ["id"] = 1, ["eventId"] = r.Event, ["criterion"] = new JsonObject { ["id"] = 77 },
            ["outcomes"] = new JsonArray(new JsonObject
                { ["id"] = r.Outcome, ["odds"] = r.Odds, ["type"] = "OT_ONE", ["status"] = "OPEN" }),
        }).ToArray()),
    }.ToJsonString();

    private sealed class FakeKambi(Func<string, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        public readonly List<string> Urls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            lock (Urls) Urls.Add(url);
            var (status, body) = reply(url);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static BookmakerOddsService Service(FakeKambi fake) => new(
        new OddsetClient(new HttpClient(fake) { BaseAddress = new Uri(OddsetClient.BaseUrl) }, NullLogger<OddsetClient>.Instance),
        new MemoryCache(new MemoryCacheOptions()), NullLogger<BookmakerOddsService>.Instance);

    [Fact]
    public async Task OneFailingBookmakerDoesNotStopTheOthers()
    {
        var fake = new FakeKambi(url => url.Contains("/betmgmse/")
            ? (HttpStatusCode.InternalServerError, "")
            : (HttpStatusCode.OK, Offers((10, 5, 2100))));
        var service = Service(fake);
        var (result, failed) = await service.GetAsync([10, 11]);

        Assert.False(result[10].ContainsKey("betmgm"));
        Assert.Equal(2.1, result[10]["unibet"][5].Odds);
        Assert.Empty(result[11]); // matchen fanns inte hos något bolag – inget påhittat pris
        Assert.Contains(("betmgm", 11L), failed);       // svarade inte = okänt
        Assert.DoesNotContain(("unibet", 11L), failed); // svarade, men har inte matchen

        // Bolaget får vila, och är fortfarande okänt – inte "saknar matchen"
        (_, failed) = await service.GetAsync([10, 11]);
        Assert.Equal(1, fake.Urls.Count(u => u.Contains("/betmgmse/")));
        Assert.Contains(("betmgm", 10L), failed);
    }

    private sealed class HangingKambi : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.ToString().Contains("/expektse/")) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Offers((10, 5, 2100))) };
        }
    }

    [Fact]
    public async Task HangingBookmakerIsGivenUpAndReportedAsFailed()
    {
        var service = new BookmakerOddsService(
            new OddsetClient(new HttpClient(new HangingKambi()) { BaseAddress = new Uri(OddsetClient.BaseUrl) }, NullLogger<OddsetClient>.Instance),
            new MemoryCache(new MemoryCacheOptions()), NullLogger<BookmakerOddsService>.Instance, TimeSpan.FromMilliseconds(200));
        var (prices, failed) = await service.GetAsync([10]).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([("expekt", 10L)], failed);
        Assert.Equal(3, prices[10].Count);
    }

    [Fact]
    public async Task FetchesInBatchesAndCaches()
    {
        var ids = Enumerable.Range(1, 25).Select(i => (long)i).ToList();
        var fake = new FakeKambi(_ => (HttpStatusCode.OK, Offers(ids.Select(i => (i, i, 2000)).ToArray())));
        var service = Service(fake);
        await service.GetAsync(ids);
        Assert.Equal(3 * BookmakerOddsService.Operators.Count, fake.Urls.Count);
        Assert.Contains(fake.Urls, u => u.StartsWith("https://eu-offering-api.kambicdn.com/offering/v2018/betmgmse/betoffer/event/"));

        await service.GetAsync(ids);
        Assert.Equal(3 * BookmakerOddsService.Operators.Count, fake.Urls.Count);
    }

    [Fact]
    public void SkipsSuspendedOffersAndClosedOutcomes()
    {
        var json = JsonNode.Parse("""
            {"betOffers":[
              {"id":1,"eventId":10,"suspended":true,"outcomes":[{"id":1,"odds":2000}]},
              {"id":2,"eventId":10,"outcomes":[{"id":2,"odds":2000,"status":"SUSPENDED"},{"id":3,"odds":1950,"status":"OPEN"},{"id":4}]}]}
            """);
        Assert.Equal([3L], BookmakerOddsService.Parse(json)[10].Keys);
    }

    [Fact]
    public void EvAtHandlesMoneyBackOnDraw()
    {
        // Vinst 45 %, oavgjort 25 %: värdet är 0,45·odds + 0,25 − 1
        var dnb = new OddsetSelection("1:1", "m", "l", "dnb", 1.60m, 0.7, null, 0.70, 0.45 * 1.60 + 0.25 - 1);
        Assert.Equal(0.45 * 1.70 + 0.25 - 1, BookmakerOddsService.EvAt(dnb, 1.70), 4);

        var win = new OddsetSelection("1:1", "m", "l", "result", 2.00m, 0.5, null, 0.50, 0);
        Assert.Equal(0.05, BookmakerOddsService.EvAt(win, 2.10), 4);
    }

    [Fact]
    public void AtPicksChosenBookmakerOrBest()
    {
        var s = new OddsetSelection("1:1", "m", "l", "result", 2.00m, 0.5, null, 0.50, 0, null,
            Prices: [new("oddset", 2.00m, 0), new("unibet", 2.10m, 0.05)]);
        Assert.Equal(2.10m, BookmakerOddsService.At(s, "best")!.Odds);
        Assert.Equal(2.00m, BookmakerOddsService.At(s, "oddset")!.Odds);
        Assert.Null(BookmakerOddsService.At(s, "betmgm")); // saknas = inget spel, inte Oddsets odds
        Assert.False(BookmakerOddsService.IsValidChoice("bet365"));
    }
}
