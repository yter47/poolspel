using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public class OutcomeService(
    PoolSpelDbContext db,
    SvenskaSpelClient ssClient,
    ILogger<OutcomeService> logger) : IOutcomeService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // Knappen, manuella tecken och bakgrundsjobbet kan gälla samma omgång samtidigt. Läsning och
    // sparning av resultatet sker därför en i taget, så att ingen skriver över den andres tecken.
    private static readonly SemaphoreSlim SaveLock = new(1, 1);

    public async Task<OutcomeDto> FetchAndStoreOutcomeAsync(int roundId)
    {
        var round = await db.Rounds.FindAsync(roundId)
            ?? throw new InvalidOperationException($"Omgång {roundId} finns inte.");

        // Det officiella resultatet har tecken och utdelning, men finns först när omgången är avgjord.
        // Innan dess används omgångens matcher, där bara avslutade matcher räknas.
        List<string> correctSigns;
        List<PrizeDivisionDto> prizes = [];
        try
        {
            var resultJson = await ssClient.GetDrawResultJsonAsync(round.GameType, round.DrawNumber);
            if (resultJson?["result"] is { } official)
            {
                correctSigns = OutcomeParser.SignsFromResult(official);
                prizes = OutcomeParser.Prizes(official);
            }
            else
            {
                var draw = await FindDrawAsync(round);
                correctSigns = draw is null ? [] : OutcomeParser.SignsFromDraw(draw);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Kunde inte hämta resultat från Svenska Spels API för {Game}", round.GameType);
            throw new InvalidOperationException("Svenska Spels API svarade inte. Försök igen.", ex);
        }

        if (correctSigns.Count == 0)
            throw new InvalidOperationException(
                $"Omgång {round.DrawNumber} hittades inte i Svenska Spels API. " +
                "Resultatet kanske inte är tillgängligt ännu, eller omgången är för gammal.");

        await SaveLock.WaitAsync();
        try
        {
            return await StoreOutcomeAsync(round, correctSigns, prizes);
        }
        finally
        {
            SaveLock.Release();
        }
    }

    private async Task<OutcomeDto> StoreOutcomeAsync(RoundEntity round, List<string> correctSigns, List<PrizeDivisionDto> prizes)
    {
        var roundId = round.Id;

        // Remove existing outcome if re-fetching
        var existingOutcome = await db.Outcomes.FirstOrDefaultAsync(o => o.RoundId == roundId);
        if (existingOutcome is not null)
        {
            var saved = JsonSerializer.Deserialize<List<string>>(existingOutcome.CorrectSignsJson, JsonOpts) ?? [];
            correctSigns = OutcomeParser.KeepKnownSigns(correctSigns, saved);
            var savedPrizes = JsonSerializer.Deserialize<List<PrizeDivisionDto>>(existingOutcome.PrizeDistributionJson, JsonOpts) ?? [];
            prizes = OutcomeParser.KeepKnownPrizes(prizes, savedPrizes);
            db.Outcomes.Remove(existingOutcome);
        }
        bool isComplete = !correctSigns.Contains(OutcomeParser.Missing);

        var outcome_ = new OutcomeEntity
        {
            RoundId = roundId,
            CorrectSignsJson = JsonSerializer.Serialize(correctSigns, JsonOpts),
            PrizeDistributionJson = JsonSerializer.Serialize(prizes, JsonOpts),
            FetchedAt = DateTime.UtcNow
        };
        db.Outcomes.Add(outcome_);

        if (isComplete)
            round.Status = "closed";
        else
            // Ett tidigare resultat kan bygga på tecken som inte längre gäller
            db.SystemResults.RemoveRange(await db.SystemResults.Where(r => r.RoundId == roundId).ToListAsync());
        await db.SaveChangesAsync();

        if (isComplete)
        {
            logger.LogInformation("Sparade resultat för omgång {DrawNumber}: {Signs}",
                round.DrawNumber, string.Join("", correctSigns));
            await CalculateSystemResultsAsync(roundId, correctSigns);
        }
        else
        {
            logger.LogWarning("Partiellt resultat för omgång {DrawNumber}: {Signs}. {Missing} matcher saknar resultat",
                round.DrawNumber, string.Join("", correctSigns), correctSigns.Count(c => c == OutcomeParser.Missing));
        }

        return new OutcomeDto(outcome_.Id, roundId, correctSigns, prizes, outcome_.FetchedAt);
    }

    public async Task<OutcomeDto> PatchEventOutcomeAsync(int roundId, int eventNumber, string sign)
    {
        if (sign is not ("1" or "X" or "2"))
            throw new ArgumentException($"Ogiltigt tecken '{sign}'. Tillåtna värden: 1, X, 2.");

        await SaveLock.WaitAsync();
        try
        {
            return await StoreEventOutcomeAsync(roundId, eventNumber, sign);
        }
        finally
        {
            SaveLock.Release();
        }
    }

    private async Task<OutcomeDto> StoreEventOutcomeAsync(int roundId, int eventNumber, string sign)
    {
        var outcome = await db.Outcomes.FirstOrDefaultAsync(o => o.RoundId == roundId)
            ?? throw new InvalidOperationException($"Ingen sparad outcome för omgång {roundId}. Hämta resultatet först.");

        var signs = JsonSerializer.Deserialize<List<string>>(outcome.CorrectSignsJson, JsonOpts) ?? [];

        // eventNumber is 1-based
        int idx = eventNumber - 1;
        if (idx < 0 || idx >= signs.Count)
            throw new ArgumentOutOfRangeException(nameof(eventNumber),
                $"Event {eventNumber} finns inte i omgångens {signs.Count} matcher.");

        signs[idx] = sign;
        outcome.CorrectSignsJson = JsonSerializer.Serialize(signs, JsonOpts);
        outcome.FetchedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        logger.LogInformation("Manuell override: omgång {RoundId} event {EventNumber} satt till '{Sign}'",
            roundId, eventNumber, sign);

        // Only calculate when all placeholders are resolved
        if (!signs.Contains(OutcomeParser.Missing))
            await CalculateSystemResultsAsync(roundId, signs);

        var prizes = JsonSerializer.Deserialize<List<PrizeDivisionDto>>(outcome.PrizeDistributionJson, JsonOpts) ?? [];
        return new OutcomeDto(outcome.Id, roundId, signs, prizes, outcome.FetchedAt);
    }

    public async Task<OutcomeDto?> GetOutcomeAsync(int roundId)
    {
        var outcome = await db.Outcomes.FirstOrDefaultAsync(o => o.RoundId == roundId);
        if (outcome is null) return null;

        var signs = JsonSerializer.Deserialize<List<string>>(outcome.CorrectSignsJson, JsonOpts) ?? [];
        var prizes = JsonSerializer.Deserialize<List<PrizeDivisionDto>>(outcome.PrizeDistributionJson, JsonOpts) ?? [];
        return new OutcomeDto(outcome.Id, roundId, signs, prizes, outcome.FetchedAt);
    }

    // ---------------------------------------------------------------------------
    // Result calculation
    // ---------------------------------------------------------------------------

    public async Task SettleSystemAsync(int systemId)
    {
        // Samma lås som när resultatet sparas: då räknas systemet antingen där eller här
        await SaveLock.WaitAsync();
        try
        {
            var system = await db.Systems.FirstOrDefaultAsync(s => s.Id == systemId);
            if (system is null) return;
            var outcome = await db.Outcomes.AsNoTracking().FirstOrDefaultAsync(o => o.RoundId == system.RoundId);
            if (outcome is null) return;
            var signs = JsonSerializer.Deserialize<List<string>>(outcome.CorrectSignsJson, JsonOpts) ?? [];
            if (signs.Count > 0 && !signs.Contains(OutcomeParser.Missing))
                await CalculateOneSystemAsync(system, signs);
        }
        finally
        {
            SaveLock.Release();
        }
    }

    private async Task CalculateSystemResultsAsync(int roundId, List<string> correctSigns)
    {
        var systems = await db.Systems
            .Where(s => s.RoundId == roundId)
            .ToListAsync();

        foreach (var system in systems)
        {
            try
            {
                await CalculateOneSystemAsync(system, correctSigns);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Kunde inte beräkna resultat för system {SystemId}", system.Id);
            }
        }
    }

    private async Task CalculateOneSystemAsync(SystemEntity system, List<string> correctSigns)
    {
        var selections = JsonSerializer.Deserialize<List<MatchSelectionData>>(system.SelectionsJson, JsonOpts) ?? [];

        // Build outcome lists per match position
        var outcomesPerMatch = selections
            .OrderBy(s => s.EventNumber)
            .Select(s => s.SelectedOutcomes ?? [])
            .ToList();

        // Enumerate all rows (Cartesian product)
        var allRows = CartesianProduct(outcomesPerMatch).ToList();

        var rowResults = new List<RowResultDto>();
        int bestCorrectCount = 0;
        int bestRowIndex = 0;

        for (int i = 0; i < allRows.Count; i++)
        {
            var row = allRows[i];
            int correct = 0;
            for (int j = 0; j < Math.Min(row.Count, correctSigns.Count); j++)
            {
                if (string.Equals(row[j], correctSigns[j], StringComparison.OrdinalIgnoreCase))
                    correct++;
            }
            rowResults.Add(new RowResultDto(i, row, correct));
            if (correct > bestCorrectCount)
            {
                bestCorrectCount = correct;
                bestRowIndex = i;
            }
        }

        // Remove existing result if recalculating
        var existing = await db.SystemResults.FirstOrDefaultAsync(r => r.SystemId == system.Id);
        if (existing is not null)
            db.SystemResults.Remove(existing);

        var result = new SystemResultEntity
        {
            SystemId = system.Id,
            RoundId = system.RoundId,
            CorrectCount = bestCorrectCount,
            BestRowIndex = bestRowIndex,
            RowResultsJson = JsonSerializer.Serialize(rowResults, JsonOpts),
            CalculatedAt = DateTime.UtcNow
        };
        db.SystemResults.Add(result);
        await db.SaveChangesAsync();

        logger.LogInformation("System {SystemId} '{Name}': bästa rad {Best}/13 rätt",
            system.Id, system.Name, bestCorrectCount);
    }

    // Minimal deserialization target for selections stored as JSONB
    private record MatchSelectionData(int EventNumber, List<string>? SelectedOutcomes);

    private static IEnumerable<List<string>> CartesianProduct(List<List<string>> sets)
    {
        IEnumerable<List<string>> seed = new[] { new List<string>() };
        return sets.Aggregate(seed, (acc, set) =>
            acc.SelectMany(row => set.Select(val => new List<string>(row) { val })));
    }

    /// <summary>Omgången direkt via nummer, annars ur listan med aktuella omgångar.</summary>
    private async Task<JsonNode?> FindDrawAsync(RoundEntity round)
    {
        var direct = await ssClient.GetDrawByNumberJsonAsync(round.GameType, round.DrawNumber);
        if (direct?["draw"] is { } draw) return draw;

        var all = await ssClient.GetDrawsJsonAsync(round.GameType);
        return all?["draws"]?.AsArray()
            .FirstOrDefault(d => d?["drawNumber"]?.ToString() == round.DrawNumber);
    }
}
