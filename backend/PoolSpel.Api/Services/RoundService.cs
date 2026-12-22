using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public class RoundService(PoolSpelDbContext db, ILogger<RoundService> logger) : IRoundService
{
    public async Task<RoundDto> UpsertRoundAsync(UpsertRoundRequest request)
    {
        var existing = await db.Rounds
            .FirstOrDefaultAsync(r => r.DrawNumber == request.DrawNumber && r.GameType == request.GameType);

        if (existing is not null)
        {
            // Update status: closed if close time is in the past
            if (request.RoundDate.HasValue && request.RoundDate < DateTime.UtcNow && existing.Status == "open")
            {
                existing.Status = "closed";
                await db.SaveChangesAsync();
            }
            return ToDto(existing);
        }

        var status = request.RoundDate.HasValue && request.RoundDate < DateTime.UtcNow ? "closed" : "open";
        var round = new RoundEntity
        {
            DrawNumber = request.DrawNumber,
            GameType = request.GameType,
            RoundDate = request.RoundDate,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };

        db.Rounds.Add(round);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Bakgrundsjobbet eller en annan flik kan ha hunnit före med samma omgång
            db.Entry(round).State = EntityState.Detached;
            var saved = await db.Rounds
                .FirstOrDefaultAsync(r => r.DrawNumber == request.DrawNumber && r.GameType == request.GameType);
            if (saved is null) throw;
            return ToDto(saved);
        }
        logger.LogInformation("Sparade ny omgång {DrawNumber} ({GameType})", request.DrawNumber, request.GameType);
        return ToDto(round);
    }

    public async Task<List<RoundDto>> GetRoundsAsync(string? gameType = null)
    {
        var query = db.Rounds.AsQueryable();
        if (!string.IsNullOrEmpty(gameType))
            query = query.Where(r => r.GameType == gameType);

        return await query
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => ToDto(r))
            .ToListAsync();
    }

    public async Task<RoundDto?> GetRoundAsync(int id)
    {
        var round = await db.Rounds.FindAsync(id);
        return round is null ? null : ToDto(round);
    }

    public async Task MarkRoundClosedAsync(int id)
    {
        var round = await db.Rounds.FindAsync(id);
        if (round is not null && round.Status == "open")
        {
            round.Status = "closed";
            await db.SaveChangesAsync();
        }
    }

    private static RoundDto ToDto(RoundEntity r) =>
        new(r.Id, r.DrawNumber, r.GameType, r.RoundDate, r.Status, r.CreatedAt);
}
