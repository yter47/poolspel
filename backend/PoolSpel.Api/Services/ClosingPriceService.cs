using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Hämtar skarpa priser nära avspark för öppna spel i dagboken. Körs varje minut av ClosingPriceWorker.
///
///   1. Har ligans odds redan hämtats av en sökning används de, utan kostnad.
///   2. Annars hämtas ligan (2 krediter) när en match startar inom <see cref="Lead"/> och saknar
///      stängningspris. En hämtning räcker för alla matcher i ligan som startar ungefär samtidigt.
///
/// Budget: högst OddsApi:ClosingMonthlyMax krediter per månad går till detta, och bara så länge
/// OddsApi:ClosingReserve krediter blir kvar till användarens egna sökningar. Är saldot okänt hämtas inget.
/// </summary>
public class ClosingPriceService(
    PoolSpelDbContext db, SharpOddsService sharp, IConfiguration configuration, TimeProvider time,
    ILogger<ClosingPriceService> logger)
{
    /// <summary>Så nära avspark hämtas priset. Ger plats för ett nytt försök om anropet misslyckas.</summary>
    public static readonly TimeSpan Lead = TimeSpan.FromMinutes(7);

    /// <summary>Ny betald hämtning av samma liga tidigast efter så här lång tid (även efter omstart).</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);

    private readonly int _monthlyMax = configuration.GetValue("OddsApi:ClosingMonthlyMax", 150);
    private readonly int _reserve = configuration.GetValue("OddsApi:ClosingReserve", 150);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<ClosingBudget> GetBudgetAsync(CancellationToken ct = default) => new(
        sharp.Status.Configured, await CreditsThisMonthAsync(ct), _monthlyMax, _reserve, sharp.Status.Remaining);

    private async Task<int> CreditsThisMonthAsync(CancellationToken ct)
    {
        var now = Now;
        var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return await db.OddsetClosingFetches.Where(f => f.FetchedAt >= month).SumAsync(f => f.Credits, ct);
    }

    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        if (!sharp.Status.Configured) return;
        var now = Now;
        var open = await db.OddsetBetLegs
            .Where(l => l.Start > now && l.Result == null && l.SharpKey != null)
            .ToListAsync(ct);

        foreach (var league in open.Where(l => SharpOddsService.SportKeys.ContainsKey(l.LeaguePath)).GroupBy(l => l.LeaguePath))
        {
            try
            {
                if (sharp.Peek(league.Key) is { } known) Apply(league, known);
                // Sparas före en betald hämtning, så att inget annat kan stoppa loggraden om krediterna
                await db.SaveChangesAsync(ct);
                var due = league.Where(IsDue).ToList();
                if (due.Count > 0) await FetchAsync(league.Key, league.ToList(), due, ct);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // T.ex. en kupong som togs bort samtidigt. Släpp ändringarna, så att nästa liga går att spara.
                logger.LogWarning(ex, "Stängningspriser för {Path} kunde inte uppdateras", league.Key);
                foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
                    entry.State = EntityState.Detached;
            }
        }
    }

    private bool IsDue(OddsetBetLegEntity leg)
    {
        var left = leg.Start - Now;
        return left > TimeSpan.Zero && left <= Lead && !ClosingLine.HasClosingPrice(leg);
    }

    private async Task FetchAsync(string path, List<OddsetBetLegEntity> open, List<OddsetBetLegEntity> due, CancellationToken ct)
    {
        void Note(string note) { foreach (var l in due) l.ClosingNote = note; }

        var since = Now - MinInterval;
        if (await db.OddsetClosingFetches.AnyAsync(f => f.LeaguePath == path && f.Ok && f.FetchedAt > since, ct)) return;
        if (await CreditsThisMonthAsync(ct) + SharpOddsService.CreditsPerFetch > _monthlyMax)
        {
            Note(ClosingLine.NoteBudget);
            return;
        }
        var remaining = await sharp.CheckRemainingAsync();
        if (remaining is null || remaining - SharpOddsService.CreditsPerFetch < _reserve)
        {
            Note(remaining is null ? ClosingLine.NoteCreditsUnknown : ClosingLine.NoteReserve);
            return;
        }

        var (league, cost) = await sharp.FetchAsync(path);
        if (cost is { } credits)
        {
            db.OddsetClosingFetches.Add(new OddsetClosingFetchEntity
            {
                LeaguePath = path, FetchedAt = Now, Ok = league is not null, Credits = credits,
            });
            // Sparas direkt, så att budgeten stämmer även om något går fel efteråt
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Stängningspriser för {Path}: {Credits} krediter, {Remaining} kvar",
                path, credits, sharp.Status.Remaining);
        }
        if (league is null) Note(ClosingLine.NoteFetchFailed);
        else Apply(open, league);
    }

    /// <summary>Sparar priset om det är nyare än det vi har och taget före avspark.</summary>
    private static void Apply(IEnumerable<OddsetBetLegEntity> legs, SharpLeague league)
    {
        foreach (var leg in legs)
        {
            var (found, prices) = SharpOddsService.Find(
                league, leg.EnglishHome ?? leg.HomeTeam, leg.EnglishAway ?? leg.AwayTeam, leg.Start);
            // En orsak sparas bara nära avspark; tidigare kan priset fortfarande dyka upp
            void Note(string note)
            {
                if (leg.Start - league.FetchedAt <= ClosingLine.MaxAge) leg.ClosingNote = note;
            }
            if (!found)
            {
                Note(ClosingLine.NoteMatchMissing);
                continue;
            }
            // Källans avsparkstid är färskare än den som sparades med kupongen
            if (prices?.Start is { } start) leg.Start = start;
            if (prices is null || SharpSelection.Fair(prices, leg.SharpKey) is not { } fair)
            {
                Note(ClosingLine.NoteLineMissing);
                continue;
            }
            // Efter avspark visar källan liveodds: de får aldrig räknas
            if (league.FetchedAt >= leg.Start) continue;
            var at = fair.UpdatedAt < league.FetchedAt ? fair.UpdatedAt : league.FetchedAt;
            // Priset som spelet valdes på säger inget om hur marknaden rörde sig efteråt
            if (leg.SharpAt is { } saved && at <= saved.AddSeconds(1))
            {
                Note(ClosingLine.NoteNotNewer);
                continue;
            }
            leg.ClosingNote = null;
            if (at <= leg.ClosingAt) continue;
            (leg.ClosingFairOdds, leg.ClosingSource, leg.ClosingAt) = (Math.Round(fair.Odds, 4), fair.Source, at);
        }
    }
}

/// <summary>Kör ClosingPriceService en gång i minuten medan appen är igång.</summary>
public class ClosingPriceWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<ClosingPriceWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<ClosingPriceService>().RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // T.ex. databasen som inte svarar. Nytt försök nästa minut.
                    logger.LogWarning(ex, "Stängningspriserna kunde inte uppdateras");
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
