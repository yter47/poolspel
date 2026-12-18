using System.Globalization;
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
    private static readonly CultureInfo SwedishCulture = new("sv-SE");

    public async Task<OutcomeDto> FetchAndStoreOutcomeAsync(int roundId)
    {
        var round = await db.Rounds.FindAsync(roundId)
            ?? throw new InvalidOperationException($"Omgång {roundId} finns inte.");

        // Try fetching the specific draw directly first, then fall back to the draws list
        JsonNode? targetDraw = null;
        try
        {
            var directJson = await ssClient.GetDrawByNumberJsonAsync(round.GameType, round.DrawNumber);
            // Direct endpoint returns { "draw": { ... } }
            targetDraw = directJson?["draw"];

            if (targetDraw is null)
            {
                // Fall back: fetch all current draws and search
                var allJson = await ssClient.GetDrawsJsonAsync(round.GameType);
                var drawsArray = allJson?["draws"]?.AsArray();
                if (drawsArray is not null)
                {
                    foreach (var draw in drawsArray)
                    {
                        var num = draw?["drawNumber"]?.GetValue<int>().ToString();
                        if (num == round.DrawNumber) { targetDraw = draw; break; }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Kunde inte hämta resultat från Svenska Spels API för {Game}", round.GameType);
            throw new InvalidOperationException("Svenska Spels API svarade inte. Försök igen.", ex);
        }

        if (targetDraw is null)
            throw new InvalidOperationException(
                $"Omgång {round.DrawNumber} hittades inte i Svenska Spels API. " +
                "Resultatet kanske inte är tillgängligt ännu, eller omgången är för gammal.");

        // Parse correct signs from drawEvents
        var drawEvents = targetDraw["drawEvents"]?.AsArray();
        if (drawEvents is null)
            throw new InvalidOperationException("Inga matchhändelser hittades för omgången.");

        var correctSigns = new List<string>();
        var missingEvents = new List<string>();
        foreach (var ev in drawEvents.OrderBy(e => e?["eventNumber"]?.GetValue<int>() ?? 0))
        {
            // Derive 1/X/2 from fulltime match score
            var outcome = DeriveOutcome(ev);

            if (outcome is null)
            {
                var evNum = ev?["eventNumber"];
                var evDesc = ev?["eventDescription"]?.GetValue<string>() ?? "okänd match";
                logger.LogWarning("Ingen outcome hittad för event {EventNumber}. Raw event JSON: {Json}",
                    evNum, ev?.ToJsonString());
                missingEvents.Add($"event {evNum} ({evDesc})");
                correctSigns.Add("?"); // placeholder — user must patch manually
            }
            else
            {
                correctSigns.Add(outcome);
            }
        }

        if (correctSigns.Count == 0)
            throw new InvalidOperationException("Inga rätta tecken hittades i resultatet.");

        bool isComplete = missingEvents.Count == 0;

        // Parse prize distribution (winDivisions)
        var prizes = ParseWinDivisions(targetDraw["winDivisions"]?.AsArray());

        // Remove existing outcome if re-fetching
        var existingOutcome = await db.Outcomes.FirstOrDefaultAsync(o => o.RoundId == roundId);
        if (existingOutcome is not null)
            db.Outcomes.Remove(existingOutcome);

        var outcome_ = new OutcomeEntity
        {
            RoundId = roundId,
            CorrectSignsJson = JsonSerializer.Serialize(correctSigns, JsonOpts),
            PrizeDistributionJson = JsonSerializer.Serialize(prizes, JsonOpts),
            FetchedAt = DateTime.UtcNow
        };
        db.Outcomes.Add(outcome_);

        // Mark round as closed
        round.Status = "closed";
        await db.SaveChangesAsync();

        if (isComplete)
        {
            logger.LogInformation("Sparade resultat för omgång {DrawNumber}: {Signs}",
                round.DrawNumber, string.Join("", correctSigns));
            await CalculateSystemResultsAsync(roundId, correctSigns);
        }
        else
        {
            logger.LogWarning("Partiellt resultat för omgång {DrawNumber}: {Signs}. Saknas: {Missing}",
                round.DrawNumber, string.Join("", correctSigns), string.Join(", ", missingEvents));
        }

        return new OutcomeDto(outcome_.Id, roundId, correctSigns, prizes, outcome_.FetchedAt);
    }

    public async Task<OutcomeDto> PatchEventOutcomeAsync(int roundId, int eventNumber, string sign)
    {
        if (sign is not ("1" or "X" or "2"))
            throw new ArgumentException($"Ogiltigt tecken '{sign}'. Tillåtna värden: 1, X, 2.");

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
        if (!signs.Contains("?"))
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

    // ---------------------------------------------------------------------------
    // Outcome derivation
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Derives 1/X/2 from the fulltime match score in a drawEvent node.
    /// Looks for the "Fulltime" entry in match.result, falls back to participants.
    /// </summary>
    private static string? DeriveOutcome(JsonNode? ev)
    {
        // Check top-level outcomes field first (set by Svenska Spel when draw is resolved)
        // Expected shape: ["1"] or ["X"] or ["2"]
        var outcomesNode = ev?["outcomes"]?.AsArray();
        if (outcomesNode is not null && outcomesNode.Count > 0)
        {
            var sign = outcomesNode[0]?.GetValue<string>();
            if (sign is "1" or "X" or "2") return sign;
        }

        var matchNode = ev?["match"];
        if (matchNode is null) return null;

        // Try match.result array — prefer sportEventResultType == "Fulltime"
        var resultArray = matchNode["result"]?.AsArray();
        if (resultArray is not null)
        {
            JsonNode? fulltimeEntry = null;
            foreach (var r in resultArray)
            {
                var rtype = r?["sportEventResultType"]?.GetValue<string>();
                if (string.Equals(rtype, "Fulltime", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(rtype, "Current", StringComparison.OrdinalIgnoreCase))
                {
                    fulltimeEntry = r;
                    if (string.Equals(rtype, "Fulltime", StringComparison.OrdinalIgnoreCase))
                        break; // prefer Fulltime over Current
                }
            }

            if (fulltimeEntry is not null)
            {
                var homeStr = fulltimeEntry["home"]?.GetValue<string>();
                var awayStr = fulltimeEntry["away"]?.GetValue<string>();
                if (int.TryParse(homeStr, out var h) && int.TryParse(awayStr, out var a))
                    return h > a ? "1" : h == a ? "X" : "2";
            }
        }

        // Fallback: match.participants home/away result fields
        var participants = matchNode["participants"]?.AsArray();
        if (participants is not null)
        {
            string? homeScore = null, awayScore = null;
            foreach (var p in participants)
            {
                var ptype = p?["type"]?.GetValue<string>();
                var score = p?["result"]?.GetValue<string>();
                if (string.Equals(ptype, "home", StringComparison.OrdinalIgnoreCase)) homeScore = score;
                else if (string.Equals(ptype, "away", StringComparison.OrdinalIgnoreCase)) awayScore = score;
            }
            if (int.TryParse(homeScore, out var h) && int.TryParse(awayScore, out var a))
                return h > a ? "1" : h == a ? "X" : "2";
        }

        return null;
    }

    // ---------------------------------------------------------------------------
    // Win division parsing
    // ---------------------------------------------------------------------------

    private List<PrizeDivisionDto> ParseWinDivisions(JsonArray? winDivisions)
    {
        var result = new List<PrizeDivisionDto>();
        if (winDivisions is null) return result;

        foreach (var div in winDivisions)
        {
            try
            {
                var name = div?["name"]?.GetValue<string>() ?? "";
                var winners = div?["numberOfWinners"]?.GetValue<int>() ?? 0;
                var amountStr = div?["winAmounts"]?[0]?["amount"]?.GetValue<string>() ?? "0";
                var amount = ParseSwedishDecimal(amountStr);
                result.Add(new PrizeDivisionDto(name, winners, amount));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Kunde inte parsa vindivision");
            }
        }

        return result;
    }

    private static decimal ParseSwedishDecimal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0m;
        if (decimal.TryParse(value, NumberStyles.Number, SwedishCulture, out var r)) return r;
        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var f)) return f;
        return 0m;
    }
}
