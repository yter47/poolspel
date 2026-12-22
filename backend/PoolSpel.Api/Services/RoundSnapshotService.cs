using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>Sparar öppna omgångar som de såg ut före spelstopp. När det sker avgörs av <see cref="SnapshotPlanner"/>.</summary>
public class RoundSnapshotService(
    PoolSpelDbContext db,
    SvenskaSpelClient ssClient,
    IRoundService roundService,
    TimeProvider clock,
    ILogger<RoundSnapshotService> logger)
{
    /// <summary>Omgångar som är öppna enligt tidigare sparade bilder.</summary>
    public async Task<List<KnownRound>> GetKnownRoundsAsync(string game, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var snapshots = await db.RoundSnapshots
            .Where(s => s.Round.GameType == game && s.CloseTime > now)
            .Select(s => new { s.RoundId, s.CloseTime, s.FetchedAt })
            .ToListAsync(ct);

        return snapshots
            .GroupBy(s => s.RoundId)
            .Select(g => g.MaxBy(s => s.FetchedAt)!)
            .Select(s => new KnownRound(s.CloseTime, s.FetchedAt))
            .ToList();
    }

    /// <summary>Hämtar spelets omgångar med ett anrop och sparar dem som står på tur.</summary>
    public async Task<SnapshotCheck> CheckAsync(string game, CancellationToken ct)
    {
        var json = await ssClient.GetDrawsJsonAsync(game).WaitAsync(ct);
        // Tiden tas när svaret har kommit: ett svar som dröjt förbi spelstopp ska inte räknas som före
        var fetchedAt = clock.GetUtcNow().UtcDateTime;

        if (json?["draws"] is not JsonArray draws)
        {
            logger.LogWarning("Oväntat svar för {Game}: ingen 'draws'-lista.", game);
            return new SnapshotCheck(fetchedAt, []);
        }

        var closeTimes = new List<DateTime>();
        foreach (var node in draws)
        {
            if (SnapshotPlanner.ReadOpenDraw(node, fetchedAt) is not { } draw) continue;
            closeTimes.Add(draw.CloseTime);
            await SaveIfDueAsync(game, draw, node!, fetchedAt, ct);
        }
        return new SnapshotCheck(fetchedAt, closeTimes);
    }

    private async Task SaveIfDueAsync(string game, OpenDraw draw, JsonNode node, DateTime fetchedAt, CancellationToken ct)
    {
        // Omgången läggs upp även om användaren inte har öppnat den, så att den också rättas
        var round = await roundService.UpsertRoundAsync(new UpsertRoundRequest(draw.DrawNumber, game, draw.CloseTime));

        var latest = await db.RoundSnapshots
            .Where(s => s.RoundId == round.Id)
            .MaxAsync(s => (DateTime?)s.FetchedAt, ct);
        if (!SnapshotPlanner.IsDue(draw.CloseTime, latest, fetchedAt)) return;

        var minutesBefore = (int)(draw.CloseTime - fetchedAt).TotalMinutes;
        db.RoundSnapshots.Add(new RoundSnapshotEntity
        {
            RoundId = round.Id,
            FetchedAt = fetchedAt,
            CloseTime = draw.CloseTime,
            MinutesBeforeClose = minutesBefore,
            DrawJson = node.ToJsonString()
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Sparade odds och fördelning för {Game} {DrawNumber}, {Minutes} min före spelstopp",
            game, draw.DrawNumber, minutesBefore);
    }
}

/// <summary>När svaret kom och spelstopp för de omgångar som var öppna.</summary>
public record SnapshotCheck(DateTime FetchedAt, List<DateTime> OpenCloseTimes);
