using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoolSpel.Api.Data;
using PoolSpel.Api.Data.Entities;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public class SavedSystemService(PoolSpelDbContext db, IConfiguration configuration, ILogger<SavedSystemService> logger) : ISavedSystemService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<SavedSystemDto> SaveSystemAsync(SaveSystemRequest request)
    {
        var round = await db.Rounds.FindAsync(request.RoundId)
            ?? throw new InvalidOperationException($"Omgång {request.RoundId} finns inte.");

        var system = new SystemEntity
        {
            RoundId = request.RoundId,
            Name = request.Name,
            TotalRows = request.TotalRows,
            CostSek = request.CostSek,
            SelectionsJson = JsonSerializer.Serialize(request.Selections, JsonOpts),
            AnalysisJson = request.AnalysisJson,
            CreatedAt = DateTime.UtcNow
        };

        db.Systems.Add(system);
        await db.SaveChangesAsync();
        logger.LogInformation("Sparade system '{Name}' för omgång {DrawNumber}", request.Name, round.DrawNumber);
        return ToDto(system);
    }

    public async Task<List<SystemOverviewDto>> GetSystemsAsync(string? gameType = null)
    {
        var query = db.Systems
            .Include(s => s.Round)
            .ThenInclude(r => r.Outcome)
            .Include(s => s.SystemResult)
            .AsQueryable();

        if (!string.IsNullOrEmpty(gameType))
            query = query.Where(s => s.Round.GameType == gameType);

        var systems = await query.OrderByDescending(s => s.CreatedAt).ToListAsync();
        return systems.Select(ToOverviewDto).ToList();
    }

    public async Task<SavedSystemDto?> GetSystemAsync(int id)
    {
        var system = await db.Systems
            .Include(s => s.SystemResult)
            .FirstOrDefaultAsync(s => s.Id == id);
        return system is null ? null : ToDto(system);
    }

    public async Task<bool> SetPlayedAsync(int id, bool played)
    {
        var system = await db.Systems.FindAsync(id);
        if (system is null) return false;

        system.IsPlayed = played;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<OverviewResponseDto> GetOverviewAsync(string? gameType = null)
    {
        var systems = await GetSystemsAsync(gameType);
        return new OverviewResponseDto(systems, PayoutCalculator.Stats(systems));
    }

    public async Task<AccuracyStatsDto> GetAccuracyStatsAsync(string? gameType = null)
    {
        var query = db.Systems
            .Include(s => s.Round)
            .ThenInclude(r => r.Outcome)
            .Where(s => s.AnalysisJson != null && s.Round.Outcome != null);

        if (!string.IsNullOrEmpty(gameType))
            query = query.Where(s => s.Round.GameType == gameType);

        var systems = await query.ToListAsync();
        var records = new List<BacktestRecord>();

        foreach (var system in systems)
        {
            if (system.Round.Outcome is null || system.AnalysisJson is null) continue;

            List<AnalysisData>? analyses;
            List<string>? correctSigns;
            try
            {
                analyses = JsonSerializer.Deserialize<List<AnalysisData>>(system.AnalysisJson, JsonOpts);
                correctSigns = JsonSerializer.Deserialize<List<string>>(system.Round.Outcome.CorrectSignsJson, JsonOpts);
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Kunde inte läsa sparad analys för system {SystemId}", system.Id);
                continue;
            }
            if (analyses is null || correctSigns is null) continue;

            foreach (var analysis in analyses)
            {
                // eventNumber är 1-baserat index i facit
                int idx = analysis.EventNumber - 1;
                if (idx < 0 || idx >= correctSigns.Count) continue;
                if (analysis.StatisticalProbability is null || string.IsNullOrEmpty(analysis.Recommendation)) continue;

                records.Add(new BacktestRecord(
                    RoundId: system.RoundId,
                    EventNumber: analysis.EventNumber,
                    CorrectSign: correctSigns[idx].ToUpperInvariant(),
                    Final: analysis.StatisticalProbability,
                    Market: analysis.MarketProbability,
                    Poisson: analysis.PoissonProbability,
                    Public: analysis.PublicDistribution,
                    Recommendation: analysis.Recommendation.ToUpperInvariant(),
                    Confidence: analysis.Confidence ?? "low"));
            }
        }

        return BacktestCalculator.Calculate(records, configuration.GetValue("Model:PoissonWeight", 0.0));
    }

    private static SavedSystemDto ToDto(SystemEntity s) =>
        new(s.Id, s.RoundId, s.Name, s.TotalRows, s.CostSek, s.CreatedAt, ToResultDto(s.SystemResult));

    private static SystemOverviewDto ToOverviewDto(SystemEntity s)
    {
        var status = s.Round.RoundDate.HasValue && s.Round.RoundDate < DateTime.UtcNow
            ? "closed"
            : s.Round.Status;
        var result = ToResultDto(s.SystemResult);
        var payout = ReadPayout(s.Round.Outcome, result);
        return new(s.Id, s.Name, s.TotalRows, s.CostSek, s.CreatedAt,
            new RoundDto(s.Round.Id, s.Round.DrawNumber, s.Round.GameType, s.Round.RoundDate, status, s.Round.CreatedAt),
            result,
            ReadSelections(s.SelectionsJson),
            s.IsPlayed, payout, payout - s.CostSek);
    }

    private static decimal? ReadPayout(OutcomeEntity? outcome, SystemResultDto? result)
    {
        if (outcome is null || result is null) return null;
        var signs = JsonSerializer.Deserialize<List<string>>(outcome.CorrectSignsJson, JsonOpts) ?? [];
        var prizes = JsonSerializer.Deserialize<List<PrizeDivisionDto>>(outcome.PrizeDistributionJson, JsonOpts) ?? [];
        return PayoutCalculator.Payout(signs, prizes, result.RowResults);
    }

    /// <summary>Tecknen per match som systemet sparades med (tom lista om JSON saknas eller är trasig).</summary>
    private static List<MatchSelection> ReadSelections(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<MatchSelection>>(json, JsonOpts) ?? [])
                .OrderBy(m => m.EventNumber)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static SystemResultDto? ToResultDto(SystemResultEntity? r)
    {
        if (r is null) return null;
        var rows = JsonSerializer.Deserialize<List<RowResultDto>>(r.RowResultsJson, JsonOpts) ?? [];
        return new SystemResultDto(r.Id, r.CorrectCount, r.BestRowIndex, rows, r.CalculatedAt);
    }

    // Privat record för att läsa sparad analys-JSON (äldre poster saknar marketProbability)
    private record AnalysisData(
        int EventNumber,
        string? Recommendation,
        string? Confidence,
        AnalysisProbability? StatisticalProbability,
        AnalysisProbability? MarketProbability,
        AnalysisProbability? PoissonProbability,
        AnalysisProbability? PublicDistribution
    );
}
