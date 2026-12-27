using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>Felaktig indata till dagboken. Meddelandet visas för användaren.</summary>
public class OddsetDiaryException(string message) : Exception(message);

/// <summary>Speldagboken: sparade kuponger, rättning för hand och stängningsvärde.</summary>
public class OddsetDiaryService(PoolSpelDbContext db, ClosingPriceService closing, TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<OddsetDiaryDto> GetAsync()
    {
        var bets = await db.OddsetBets.AsNoTracking().Include(b => b.Legs)
            .OrderByDescending(b => b.PlacedAt).ThenByDescending(b => b.Id).ToListAsync();
        var now = Now;
        var dtos = bets.Select(b => ToDto(b, now)).ToList();
        return new OddsetDiaryDto(dtos, Summarize(dtos), await closing.GetBudgetAsync());
    }

    public async Task<OddsetBetDto> SaveAsync(SaveOddsetBetRequest request)
    {
        var key = Required(request.ClientKey, 64, "Kupongens nyckel");
        if (await FindByKeyAsync(key) is { } existing) return ToDto(existing, Now);

        var legs = request.Legs ?? [];
        if (legs.Count is < 1 or > OddsetService.MaxEvents)
            throw new OddsetDiaryException($"En kupong har 1–{OddsetService.MaxEvents} spel.");
        if (legs.Any(l => l is null) || legs.Select(l => l.EventId).Distinct().Count() != legs.Count)
            throw new OddsetDiaryException("Kupongen kan bara ha ett spel per match.");

        return await AddAsync(new OddsetBetEntity
        {
            ClientKey = key,
            Bookmaker = Bookmaker(request.Bookmaker),
            PlacedAt = Now,
            StakePerRow = Stake(request.StakePerRow),
            Sizes = Sizes(request.Sizes, legs.Count),
            Legs = legs.Select(ToEntity).ToList(),
        });
    }

    /// <summary>Kupong som skrivs in för hand. Resultatet kan följa med direkt.</summary>
    public async Task<OddsetBetDto> SaveManualAsync(SaveManualBetRequest request)
    {
        var key = Required(request.ClientKey, 64, "Kupongens nyckel");
        if (await FindByKeyAsync(key) is { } existing) return ToDto(existing, Now);

        var legs = request.Legs ?? [];
        if (legs.Count is < 1 or > OddsetService.MaxEvents || legs.Any(l => l is null))
            throw new OddsetDiaryException($"En kupong har 1–{OddsetService.MaxEvents} spel.");

        var now = Now;
        var entities = legs.Select((l, i) => ToManualEntity(l, i, now)).ToList();
        var firstStart = entities.Min(l => l.Start);
        return await AddAsync(new OddsetBetEntity
        {
            ClientKey = key,
            Bookmaker = Bookmaker(request.Bookmaker),
            // När kupongen lades är okänt, men senast vid första avspark
            PlacedAt = firstStart < now ? firstStart : now,
            StakePerRow = Stake(request.StakePerRow),
            Sizes = Sizes(request.Sizes, legs.Count),
            Legs = entities,
        });
    }

    private async Task<OddsetBetDto> AddAsync(OddsetBetEntity bet)
    {
        db.OddsetBets.Add(bet);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Samma kupong skickades två gånger samtidigt
            db.ChangeTracker.Clear();
            if (await FindByKeyAsync(bet.ClientKey) is not { } saved) throw;
            return ToDto(saved, Now);
        }
        return ToDto(bet, Now);
    }

    public async Task<OddsetBetDto?> UpdateAsync(int id, UpdateOddsetBetRequest request)
    {
        if (await FindAsync(id) is not { } bet) return null;
        bet.Bookmaker = Bookmaker(request.Bookmaker);
        bet.StakePerRow = Stake(request.StakePerRow);
        bet.Sizes = Sizes(request.Sizes, bet.Legs.Count);
        foreach (var change in request.Legs ?? [])
            Leg(bet, change.Id).Odds = Odds(change.Odds);
        await db.SaveChangesAsync();
        return ToDto(bet, Now);
    }

    public async Task<OddsetBetDto?> SetResultsAsync(int id, SetOddsetResultsRequest request)
    {
        if (await FindAsync(id) is not { } bet) return null;
        foreach (var r in request.Results ?? [])
        {
            var leg = Leg(bet, r.LegId);
            SetResult(leg, r.Result, Now);
        }
        await db.SaveChangesAsync();
        return ToDto(bet, Now);
    }

    private static void SetResult(OddsetBetLegEntity leg, string? result, DateTime now)
    {
        if (!OddsetSettlement.IsValid(result, leg.Kind))
            throw new OddsetDiaryException($"Resultatet går inte att använda för {leg.Label}.");
        // Bara ogiltigt (t.ex. inställd match) kan vara känt före avspark
        if (result is not (null or OddsetSettlement.Void) && result != leg.Result && leg.Start > now)
            throw new OddsetDiaryException($"{leg.HomeTeam} – {leg.AwayTeam} har inte startat ännu.");
        leg.Result = result;
    }

    public async Task<bool> DeleteAsync(int id)
    {
        if (await FindAsync(id) is not { } bet) return false;
        db.OddsetBets.Remove(bet);
        await db.SaveChangesAsync();
        return true;
    }

    private Task<OddsetBetEntity?> FindAsync(int id) =>
        db.OddsetBets.Include(b => b.Legs).FirstOrDefaultAsync(b => b.Id == id);

    private Task<OddsetBetEntity?> FindByKeyAsync(string key) =>
        db.OddsetBets.Include(b => b.Legs).FirstOrDefaultAsync(b => b.ClientKey == key);

    // ---------------------------------------------------------------------------
    // Kontroll av indata
    // ---------------------------------------------------------------------------

    private static readonly string[] KnownBookmakers = ["oddset", "betmgm", "leovegas", "unibet", "expekt"];

    /// <summary>Kända bolag sparas med sin nyckel även om namnet skrevs för hand ("BetMGM").</summary>
    private static string Bookmaker(string? value)
    {
        var name = Required(value, 50, "Spelbolaget");
        return KnownBookmakers.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
    }

    private static decimal Stake(decimal stake)
    {
        stake = Math.Round(stake, 2);
        return stake is > 0 and <= 100_000 ? stake : throw new OddsetDiaryException("Insatsen per rad måste vara mellan 0,01 och 100 000 kr.");
    }

    private static decimal Odds(decimal odds)
    {
        odds = Math.Round(odds, 3);
        return odds is > 1 and <= 10_000 ? odds : throw new OddsetDiaryException("Oddset måste vara högre än 1,00.");
    }

    private static string Sizes(List<int>? sizes, int legs)
    {
        var valid = (sizes ?? []).Distinct().Order().ToList();
        return valid.Count > 0 && valid.All(k => k >= 1 && k <= legs)
            ? string.Join(',', valid)
            : throw new OddsetDiaryException("Välj minst en spelform som passar antalet spel.");
    }

    private static OddsetBetLegEntity Leg(OddsetBetEntity bet, int id) =>
        bet.Legs.FirstOrDefault(l => l.Id == id) ?? throw new OddsetDiaryException("Spelet finns inte på kupongen.");

    private static string Required(string? value, int max, string name) =>
        Text(value, max) ?? throw new OddsetDiaryException($"{name} saknas.");

    private static string? Text(string? value, int max)
    {
        value = value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];
    }

    /// <summary>PostgreSQL kräver UTC.</summary>
    private static DateTime Utc(DateTime t) =>
        t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : t.ToUniversalTime();

    private static OddsetBetLegEntity ToManualEntity(SaveManualLeg l, int position, DateTime now)
    {
        var start = Utc(l.Start);
        if (start < now.AddYears(-2) || start > now.AddYears(1)) throw new OddsetDiaryException("Kontrollera matchens datum.");
        var leg = new OddsetBetLegEntity
        {
            Position = position,
            HomeTeam = Required(l.HomeTeam, 200, "Hemmalaget"),
            AwayTeam = Required(l.AwayTeam, 200, "Bortalaget"),
            Start = start,
            Market = "Inlagt för hand",
            Label = Required(l.Label, 300, "Spelet"),
            Kind = ClosingLine.ManualKind,
            Odds = Odds(l.Odds),
        };
        SetResult(leg, l.Result, now);
        return leg;
    }

    private static OddsetBetLegEntity ToEntity(SaveOddsetLeg l, int position)
    {
        if (l.Probability is not (> 0 and <= 1)) throw new OddsetDiaryException("Chansen måste vara mellan 0 och 100 %.");
        var path = l.LeaguePath is { } p && OddsetService.IsValidPath(p) ? p : "";
        bool sharp = l is { SharpFairOdds: > 1, SharpAt: not null } && !string.IsNullOrWhiteSpace(l.SharpSource);
        bool news = l.NewsVerdict is "ok" or "warning" or "avoid";
        return new OddsetBetLegEntity
        {
            Position = position,
            EventId = l.EventId,
            SelectionId = Text(l.SelectionId, 100) ?? "",
            HomeTeam = Required(l.HomeTeam, 200, "Hemmalaget"),
            AwayTeam = Required(l.AwayTeam, 200, "Bortalaget"),
            League = Text(l.League, 200) ?? "",
            LeaguePath = path,
            EnglishHome = Text(l.EnglishHome, 200),
            EnglishAway = Text(l.EnglishAway, 200),
            Start = Utc(l.Start),
            Market = Required(l.Market, 200, "Marknaden"),
            Label = Required(l.Label, 300, "Spelet"),
            Kind = Text(l.Kind, 30) ?? "",
            Odds = Odds(l.Odds),
            Probability = l.Probability,
            SharpKey = l.SharpKey is { } k && SharpSelection.IsValid(k) ? k : null,
            SharpFairOdds = sharp ? l.SharpFairOdds : null,
            SharpSource = sharp ? Text(l.SharpSource, 100) : null,
            SharpAt = sharp ? Utc(l.SharpAt!.Value) : null,
            NewsVerdict = news ? l.NewsVerdict : null,
            NewsReason = news ? Text(l.NewsReason, 2000) : null,
            NewsSource = news ? Text(l.NewsSource, 1000) : null,
            NewsCheckedAt = news && l.NewsCheckedAt is { } at ? Utc(at) : null,
        };
    }

    // ---------------------------------------------------------------------------
    // Visning
    // ---------------------------------------------------------------------------

    /// <summary>true när kupongens alla rader är avgjorda, även om någon match återstår.</summary>
    public static bool IsSettled(OddsetBetEntity bet) => Settle(bet).Settled;

    private static SettlementResult Settle(OddsetBetEntity bet) =>
        OddsetSettlement.Settle(bet.Legs.Select(l => (l.Odds, l.Result)).ToList(), SizesOf(bet), bet.StakePerRow);

    private static List<int> SizesOf(OddsetBetEntity bet) =>
        bet.Sizes.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList();

    private static OddsetBetDto ToDto(OddsetBetEntity bet, DateTime now)
    {
        var legs = bet.Legs.OrderBy(l => l.Position).ToList();
        var sizes = SizesOf(bet);
        var s = Settle(bet);
        return new OddsetBetDto(bet.Id, bet.Bookmaker, bet.PlacedAt, bet.StakePerRow, sizes, s.Rows, s.TotalStake,
            s.Settled, s.UndecidedRows, s.PayoutSoFar, s.DecidedStake,
            s.Settled ? s.PayoutSoFar : null, s.Settled ? s.PayoutSoFar - s.TotalStake : null,
            legs.Select(l => ToDto(l, now)).ToList());
    }

    private static OddsetBetLegDto ToDto(OddsetBetLegEntity l, DateTime now)
    {
        var status = ClosingLine.Status(l, now);
        double? value = l.ClosingFairOdds is { } fair ? Math.Round(ClosingLine.Value(l.Odds, fair), 4) : null;
        return new OddsetBetLegDto(l.Id, l.EventId, l.HomeTeam, l.AwayTeam, l.League, l.Start,
            l.Market, l.Label, l.Kind, l.Odds, l.Probability, l.SharpFairOdds, l.SharpSource, l.SharpAt,
            l.NewsVerdict, l.NewsReason, l.NewsSource, l.NewsCheckedAt,
            l.Result, OddsetSettlement.CanRefund(l.Kind),
            status, l.ClosingNote, l.ClosingFairOdds, l.ClosingSource, l.ClosingAt,
            l.ClosingAt is { } at ? (int)Math.Ceiling((l.Start - at).TotalMinutes) : null,
            status == ClosingLine.Closing ? value : null, status == ClosingLine.Early ? value : null);
    }

    private static OddsetDiarySummary Summarize(List<OddsetBetDto> bets)
    {
        var open = bets.Where(b => !b.Settled).ToList();
        // Ett ogiltigt spel blev aldrig av och säger inget om oddset
        var legs = bets.SelectMany(b => b.Legs).Where(l => l.Result != OddsetSettlement.Void).ToList();
        var known = legs.Where(l => l.Clv is not null).ToList();
        int Count(params string[] statuses) => legs.Count(l => statuses.Contains(l.ClosingStatus));
        return new OddsetDiarySummary(
            // Avgjorda rader räknas direkt, även om andra rader på kupongen återstår (t.ex. singlar)
            bets.Count(b => b.Settled), bets.Sum(b => b.DecidedStake), bets.Sum(b => b.PayoutSoFar),
            bets.Sum(b => b.PayoutSoFar - b.DecidedStake),
            open.Count, open.Sum(b => b.TotalStake - b.DecidedStake),
            new ClosingLineSummary(
                known.Count > 0 ? Math.Round(known.Average(l => l.Clv!.Value), 4) : null,
                known.Count, known.Select(l => l.EventId).Distinct().Count(), known.Count(l => l.Clv > 0),
                Count(ClosingLine.Early), Count(ClosingLine.Missed),
                Count(ClosingLine.NoLeague, ClosingLine.NoMarket), Count(ClosingLine.Pending)));
    }
}

public static class OddsetDiaryRegistration
{
    /// <summary>Speldagboken med bakgrundshämtning av stängningspriser.</summary>
    public static IServiceCollection AddOddsetDiary(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OddsApiCredits>();
        services.AddScoped<ClosingPriceService>();
        services.AddScoped<OddsetDiaryService>();
        services.AddHostedService<ClosingPriceWorker>();
        return services;
    }
}
