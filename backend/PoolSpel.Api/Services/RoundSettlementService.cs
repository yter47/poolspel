using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Rättar omgångar vars spelstopp har passerat via <see cref="IOutcomeService"/>, en åt gången.
/// När det sker avgörs av <see cref="SettlementPlanner"/>.
/// </summary>
public class RoundSettlementService(
    PoolSpelDbContext db,
    IOutcomeService outcomeService,
    TimeProvider clock,
    ILogger<RoundSettlementService> logger)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>Paus mellan två omgångar när flera väntar, t.ex. när datorn varit av länge.</summary>
    public static readonly TimeSpan PauseBetweenRounds = TimeSpan.FromMinutes(5);

    /// <summary>Planen räknas om så här ofta (bara databasen), eftersom nya omgångar kan ha tillkommit.</summary>
    public static readonly TimeSpan ReplanInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// Rättar den senaste omgången som står på tur och returnerar när nästa körning ska ske.
    /// Kastar bara om försöket inte ska räknas: utan nät, eller när Svenska Spel vill ha färre anrop.
    /// </summary>
    public async Task<DateTime> SettleNextAsync()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var oldest = now - SettlementPlanner.MaxAge;
        var rounds = await db.Rounds.AsNoTracking()
            .Include(r => r.Outcome)
            .Where(r => r.RoundDate > oldest)
            .ToListAsync();

        var planned = rounds
            .Where(r => !IsComplete(r.Outcome))
            .Select(r => (Round: r, Next: NextAttempt(r)))
            .Where(p => p.Next is not null)
            .ToList();

        var due = planned.Where(p => p.Next <= now).OrderByDescending(p => p.Round.RoundDate).ToList();
        if (due.Count == 0)
            return planned.Select(p => p.Next!.Value).Append(now + ReplanInterval).Min();

        await SettleAsync(due[0].Round.Id, now);
        return now + PauseBetweenRounds;
    }

    private async Task SettleAsync(int roundId, DateTime now)
    {
        try
        {
            await outcomeService.FetchAndStoreOutcomeAsync(roundId);
        }
        catch (Exception ex) when (!ApiFailure.IsOffline(ex) && !ApiFailure.IsBlocked(ex))
        {
            logger.LogInformation("Automatisk rättning av omgång {RoundId} gick inte den här gången: {Message}", roundId, ex.Message);
        }

        // Efter ett fel kan kontexten ha kvar ändringar som inte gick att spara
        db.ChangeTracker.Clear();
        var round = await db.Rounds.Include(r => r.Outcome).FirstOrDefaultAsync(r => r.Id == roundId);
        if (round is null) return;
        round.SettlementAttempts++;
        round.LastSettlementAttemptAt = now;
        await db.SaveChangesAsync();

        if (!IsComplete(round.Outcome) && NextAttempt(round) is null)
            logger.LogWarning("Ger upp automatisk rättning av {Game} {DrawNumber} efter {Attempts} försök. Knappen för att hämta resultat fungerar fortfarande.",
                round.GameType, round.DrawNumber, round.SettlementAttempts);
    }

    private static DateTime? NextAttempt(RoundEntity round) =>
        SettlementPlanner.NextAttempt(round.RoundDate!.Value, round.LastSettlementAttemptAt, round.SettlementAttempts);

    private static bool IsComplete(OutcomeEntity? outcome) =>
        outcome is not null && SettlementPlanner.IsComplete(
            JsonSerializer.Deserialize<List<string>>(outcome.CorrectSignsJson, JsonOpts) ?? [],
            JsonSerializer.Deserialize<List<PrizeDivisionDto>>(outcome.PrizeDistributionJson, JsonOpts) ?? []);
}
