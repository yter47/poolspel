using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface ISavedSystemService
{
    Task<SavedSystemDto> SaveSystemAsync(SaveSystemRequest request);
    Task<List<SystemOverviewDto>> GetSystemsAsync(string? gameType = null);
    Task<SavedSystemDto?> GetSystemAsync(int id);
    /// <summary>Markerar om systemet spelades. False om systemet inte finns.</summary>
    Task<bool> SetPlayedAsync(int id, bool played);
    Task<OverviewResponseDto> GetOverviewAsync(string? gameType = null);
    Task<AccuracyStatsDto> GetAccuracyStatsAsync(string? gameType = null);
}
