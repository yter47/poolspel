using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Tests;

/// <summary>Kör bakgrundsjobbet mot påhittad klocka, databas i minnet och påhittat API.</summary>
public class AutomationServiceTests
{
    private static readonly DateTime Close = new(2026, 12, 26, 14, 59, 0, DateTimeKind.Utc);

    private sealed class FakeClock(DateTime start) : TimeProvider
    {
        public DateTime Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class FakeApi(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public Func<string, HttpResponseMessage> Respond { get; set; } = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            lock (Calls) Calls.Add(path);
            return Task.FromResult(Respond(path));
        }
    }

    private sealed class App
    {
        public FakeClock Clock { get; }
        public FakeApi Api { get; }
        public ServiceProvider Services { get; }
        public Dictionary<string, string?> Settings { get; } = [];
        public AutomationService Job { get; private set; }

        public App(DateTime now, Func<string, HttpResponseMessage>? respond = null)
        {
            Clock = new FakeClock(now);
            Api = new FakeApi(respond ?? (_ => NotFound()));
            var dbName = Guid.NewGuid().ToString();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<PoolSpelDbContext>(o => o.UseInMemoryDatabase(dbName));
            services.AddSingleton<TimeProvider>(Clock);
            services.AddScoped(_ => new SvenskaSpelClient(
                new HttpClient(Api, disposeHandler: false) { BaseAddress = new Uri("http://test/") },
                NullLogger<SvenskaSpelClient>.Instance));
            services.AddScoped<IRoundService, RoundService>();
            services.AddScoped<IOutcomeService, OutcomeService>();
            services.AddScoped<RoundSnapshotService>();
            services.AddScoped<RoundSettlementService>();
            Services = services.BuildServiceProvider(validateScopes: true);
            Job = NewJob();
        }

        private AutomationService NewJob() => new(
            Services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(Settings).Build(),
            Clock, NullLogger<AutomationService>.Instance);

        public void Restart() => Job = NewJob();

        /// <summary>Datorn är igång i den här perioden.</summary>
        public async Task RunUntilAsync(DateTime end)
        {
            for (; Clock.Now < end; Clock.Now = Clock.Now.AddMinutes(1))
                await Job.RunDueAsync(default);
        }

        public T Db<T>(Func<PoolSpelDbContext, T> read)
        {
            using var scope = Services.CreateScope();
            return read(scope.ServiceProvider.GetRequiredService<PoolSpelDbContext>());
        }

        public List<RoundSnapshotEntity> Snapshots() =>
            Db(db => db.RoundSnapshots.Include(s => s.Round).OrderBy(s => s.FetchedAt).ToList());

        public int AddRound(DateTime close, string number = "4984", string? signs = null, string prizes = "[]") => Db(db =>
        {
            var round = new RoundEntity { DrawNumber = number, GameType = "stryktipset", RoundDate = close };
            if (signs is not null)
                round.Outcome = new OutcomeEntity { CorrectSignsJson = SignsJson(signs), PrizeDistributionJson = prizes };
            db.Rounds.Add(round);
            db.SaveChanges();
            return round.Id;
        });
    }

    private static string SignsJson(string signs) => JsonSerializer.Serialize(signs.Select(c => c.ToString()));
    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);
    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string DrawJson(int number, DateTime close) => $$"""
        {"drawNumber":{{number}},"drawState":"Open","regCloseTime":"{{close:yyyy-MM-ddTHH:mm:ss}}+00:00",
         "currentNetSale":"2156583,00","fund":null,
         "drawEvents":[{"eventNumber":1,"odds":{"one":"4,10","x":"4,20","two":"1,87"},"startOdds":{"one":"4,00","x":"4,20","two":"1,84"},
           "svenskaFolket":{"one":"32","x":"24","two":"44","refOne":"31","refX":"25","refTwo":"44"} }]}
        """;

    private static HttpResponseMessage Draws(params string[] draws) => Json($$"""{"draws":[{{string.Join(",", draws)}}]}""");

    private static HttpResponseMessage Result(string signs = "1X21X21X21X21", bool prizes = true) => Json($$"""
        {"result":{"events":[{{string.Join(",", signs.Select((s, i) => $$"""{"eventNumber":{{i + 1}},"outcome":"{{s}}"}"""))}}],
         "distribution":[{{(prizes ? string.Join(",", new[] { 13, 12, 11, 10 }.Select(d => $$"""{"name":"{{d}} rätt","winners":5,"amount":"100,00"}""")) : "")}}]} }
        """);

    /// <summary>Bara Stryktipset har en öppen omgång.</summary>
    private static Func<string, HttpResponseMessage> OpenRound(DateTime close) => path => path switch
    {
        "stryktipset/draws" => Draws(DrawJson(4985, close)),
        "europatipset/draws" => Draws(),
        _ => NotFound()
    };

    // -- Bilder före spelstopp ------------------------------------------------

    [Fact]
    public async Task Pc_that_is_always_on_saves_each_stage_and_what_was_known()
    {
        var app = new App(Close.AddDays(-3), OpenRound(Close));
        await app.RunUntilAsync(Close.AddHours(2));

        var saved = app.Snapshots();
        Assert.Equal([4320, 1440, 180, 45, 10], saved.Select(s => s.MinutesBeforeClose));
        Assert.All(saved, s => Assert.True(s.FetchedAt < s.CloseTime));
        var draw = JsonDocument.Parse(saved[^1].DrawJson).RootElement;
        Assert.Equal("2156583,00", draw.GetProperty("currentNetSale").GetString());
        Assert.Equal("31", draw.GetProperty("drawEvents")[0].GetProperty("svenskaFolket").GetProperty("refOne").GetString());
        Assert.Equal("4,00", draw.GetProperty("drawEvents")[0].GetProperty("startOdds").GetProperty("one").GetString());
        Assert.Equal(("4985", "stryktipset"), (saved[0].Round.DrawNumber, saved[0].Round.GameType));
    }

    [Fact]
    public async Task Pc_that_wakes_late_takes_one_snapshot_and_marks_the_real_distance()
    {
        var app = new App(Close.AddDays(-3), OpenRound(Close));
        await app.RunUntilAsync(Close.AddDays(-3).AddMinutes(5));
        app.Clock.Now = Close.AddMinutes(-30);   // vaknar
        await app.RunUntilAsync(Close.AddMinutes(-20));

        Assert.Equal([4320, 30], app.Snapshots().Select(s => s.MinutesBeforeClose));
    }

    [Fact]
    public async Task Answer_that_arrives_after_close_is_not_saved()
    {
        var app = new App(Close.AddSeconds(-5));
        app.Api.Respond = path =>
        {
            app.Clock.Now = Close.AddSeconds(3);
            return OpenRound(Close)(path);
        };
        await app.Job.RunDueAsync(default);

        Assert.Contains("stryktipset/draws", app.Api.Calls);
        Assert.Empty(app.Snapshots());
    }

    [Fact]
    public async Task Restart_does_not_ask_again_for_a_round_that_is_already_saved()
    {
        var app = new App(Close.AddHours(-40), OpenRound(Close));
        await app.Job.RunDueAsync(default);
        app.Clock.Now = app.Clock.Now.AddMinutes(10);
        app.Restart();
        await app.Job.RunDueAsync(default);

        Assert.Single(app.Api.Calls, "stryktipset/draws");
        Assert.Single(app.Snapshots());
    }

    [Fact]
    public async Task Failure_near_close_is_retried_before_close()
    {
        var app = new App(Close.AddHours(-1), OpenRound(Close));
        await app.RunUntilAsync(Close.AddMinutes(-11));
        app.Api.Respond = _ => throw new HttpRequestException("inget nät");
        await app.RunUntilAsync(Close.AddMinutes(-8));
        app.Api.Respond = OpenRound(Close);
        await app.RunUntilAsync(Close.AddHours(1));

        Assert.InRange(app.Snapshots()[^1].MinutesBeforeClose, 1, 8);
    }

    [Theory]
    [InlineData("""{"draws":[]}""")]
    [InlineData("""{"error":null}""")]
    [InlineData("""{"draws":[{"drawNumber":4985,"drawState":"Paused"}]}""")]
    public async Task One_odd_answer_does_not_lose_the_remaining_snapshots(string answer)
    {
        foreach (var restart in new[] { false, true })
        {
            var app = new App(Close.AddHours(-30), OpenRound(Close));
            await app.RunUntilAsync(Close.AddHours(-3));
            if (restart) app.Restart();
            app.Api.Respond = _ => Json(answer);
            await app.Job.RunDueAsync(default);
            app.Clock.Now = app.Clock.Now.AddMinutes(1);
            app.Api.Respond = OpenRound(Close);
            await app.RunUntilAsync(Close.AddHours(1));

            var minutes = app.Snapshots().Select(s => s.MinutesBeforeClose).ToList();
            Assert.Equal([1800, 1440], minutes.Take(2));
            Assert.InRange(minutes[2], 170, 179);
            Assert.Equal([45, 10], minutes.Skip(3));
        }
    }

    [Fact]
    public async Task Round_that_is_really_gone_gives_few_calls()
    {
        var app = new App(Close.AddDays(-5), OpenRound(Close));
        await app.Job.RunDueAsync(default);
        app.Api.Respond = path => path.EndsWith("/draws") ? Draws() : NotFound();
        await app.RunUntilAsync(Close);

        Assert.InRange(app.Api.Calls.Count(c => c == "stryktipset/draws"), 5, 35);
    }

    // -- Artighet mot API:t ---------------------------------------------------

    [Fact]
    public async Task Normal_week_makes_few_calls()
    {
        // Söndag kväll till söndag kväll, en omgång per spel, datorn alltid på
        var start = new DateTime(2026, 12, 20, 16, 0, 0, DateTimeKind.Utc);
        var closes = new Dictionary<string, DateTime> { ["stryktipset"] = Close, ["europatipset"] = Close.AddHours(23) };
        var app = new App(start);
        app.Api.Respond = path =>
        {
            var parts = path.Split('/');
            var close = closes[parts[0]];
            if (parts.Length == 2) return app.Clock.Now < close ? Draws(DrawJson(4985, close)) : Draws();
            return parts[^1] == "result" && app.Clock.Now > close.AddHours(9) ? Result() : NotFound();
        };
        await app.RunUntilAsync(start.AddDays(9));

        Assert.All(app.Db(db => db.Rounds.Include(r => r.Outcome).ToList()), r => Assert.NotNull(r.Outcome));
        Assert.Equal(10, app.Snapshots().Count);
        Assert.InRange(app.Api.Calls.Count, 20, 40);
        Assert.InRange(app.Api.Calls.Count(c => c.Count(ch => ch == '/') > 1), 2, 10);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Refusal_pauses_all_calls(HttpStatusCode status)
    {
        var app = new App(Close.AddHours(-1), _ => new HttpResponseMessage(status));
        app.AddRound(Close.AddDays(-7));
        await app.RunUntilAsync(Close.AddHours(10));
        Assert.Single(app.Api.Calls);
        Assert.Equal(0, app.Db(db => db.Rounds.Single().SettlementAttempts));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("av")]
    public async Task Setting_turns_everything_off(string value)
    {
        var app = new App(Close.AddHours(-1), OpenRound(Close));
        app.AddRound(Close.AddDays(-7));
        app.Settings["Automation:Enabled"] = value;
        app.Restart();
        await app.RunUntilAsync(Close.AddHours(1));
        Assert.Empty(app.Api.Calls);
    }

    // -- Rättning -------------------------------------------------------------

    [Fact]
    public async Task Rounds_missed_while_the_pc_was_off_are_settled_newest_first_with_pauses()
    {
        var app = new App(Close, path => path.EndsWith("/result") ? Result() : Draws());
        app.AddRound(Close.AddDays(-14), "4983");
        app.AddRound(Close.AddDays(-7), "4984");
        app.AddRound(Close.AddDays(-200), "4950");          // för gammal
        app.AddRound(Close.AddHours(-2), "4985");           // matcherna pågår
        app.AddRound(Close.AddDays(-21), "4982", "1X21X21X21X21",
            JsonSerializer.Serialize(new[] { 13, 12, 11, 10 }.Select(d => new { name = $"{d} rätt", numberOfWinners = 1, winAmount = 9m })));

        await app.Job.RunDueAsync(default);
        Assert.Equal(["stryktipset/draws/4984/result"], app.Api.Calls.Where(c => c.EndsWith("result")));
        await app.RunUntilAsync(Close.AddHours(2));
        Assert.Equal(["stryktipset/draws/4984/result", "stryktipset/draws/4983/result"], app.Api.Calls.Where(c => c.EndsWith("result")));
    }

    [Fact]
    public async Task Round_that_never_completes_is_given_up_even_across_restarts()
    {
        var app = new App(Close, path => path.EndsWith("/result") ? Result(prizes: false) : Draws());
        app.AddRound(Close);
        for (var day = 1; day <= 50; day++)
        {
            await app.RunUntilAsync(Close.AddDays(day));
            app.Restart();
        }
        Assert.Equal(SettlementPlanner.Stages.Count, app.Api.Calls.Count(c => c.EndsWith("result")));
    }

    [Fact]
    public async Task Being_offline_does_not_use_up_attempts()
    {
        var app = new App(Close.AddDays(30), _ => throw new HttpRequestException("inget nät"));
        app.AddRound(Close);
        await app.RunUntilAsync(Close.AddDays(32));
        Assert.Equal(0, app.Db(db => db.Rounds.Single().SettlementAttempts));

        app.Api.Respond = path => path.EndsWith("/result") ? Result() : Draws();
        await app.RunUntilAsync(Close.AddDays(32).AddHours(2));
        Assert.Equal(SignsJson("1X21X21X21X21"), app.Db(db => db.Outcomes.Single().CorrectSignsJson));
    }

    [Fact]
    public async Task Manual_signs_and_known_amounts_survive_when_the_source_lacks_them()
    {
        var app = new App(Close.AddDays(1), path => path.EndsWith("/result") ? Result("1X21X21X21X2?", prizes: false) : Draws());
        app.AddRound(Close, signs: "1X21X21X21X22", prizes: """[{"name":"13 rätt","numberOfWinners":1,"winAmount":9}]""");
        await app.Job.RunDueAsync(default);

        var outcome = app.Db(db => db.Outcomes.Single());
        Assert.Equal(SignsJson("1X21X21X21X22"), outcome.CorrectSignsJson);
        Assert.Contains("\"winAmount\":9", outcome.PrizeDistributionJson);
    }

    [Fact]
    public async Task Button_job_and_manual_sign_at_the_same_time_do_not_collide()
    {
        for (var i = 0; i < 20; i++)
        {
            using var together = new Barrier(7);
            var app = new App(Close.AddDays(1), path =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(10));
                return Result("1X21X21X21X2?");
            });
            var id = app.AddRound(Close, signs: "????????????" + "?");

            async Task InScope(Func<IOutcomeService, Task> run)
            {
                using var scope = app.Services.CreateScope();
                await run(scope.ServiceProvider.GetRequiredService<IOutcomeService>());
            }
            await Task.WhenAll(Enumerable.Range(0, 6)
                .Select(_ => Task.Run(() => InScope(s => s.FetchAndStoreOutcomeAsync(id))))
                .Append(Task.Run(async () =>
                {
                    together.SignalAndWait(TimeSpan.FromSeconds(10));
                    await InScope(s => s.PatchEventOutcomeAsync(id, 13, "2"));
                })));

            Assert.Equal(SignsJson("1X21X21X21X22"), app.Db(db => db.Outcomes.Single().CorrectSignsJson));
        }
    }

    // -- Får aldrig störa appen -----------------------------------------------

    [Fact]
    public async Task Broken_job_neither_throws_nor_delays_start()
    {
        using var empty = new ServiceCollection().BuildServiceProvider();   // ingen databas alls
        var job = new AutomationService(empty.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().Build(), new FakeClock(Close), NullLogger<AutomationService>.Instance);
        await job.RunDueAsync(default);

        await ((IHostedService)job).StartAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(job.ExecuteTask!.IsCompleted);
        await job.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(job.ExecuteTask.IsCompletedSuccessfully);
    }
}
