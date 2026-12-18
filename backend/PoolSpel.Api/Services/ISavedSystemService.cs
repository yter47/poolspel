using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface ISavedSystemService
{
    Task<SavedSystemDto> SaveSystemAsync(SaveSystemRequest request);
    Task<List<SystemOverviewDto>> GetSystemsAsync(string? gameType = null);
    Task<SavedSystemDto?> GetSystemAsync(int id);
    Task<OverviewResponseDto> GetOverviewAsync(string? gameType = null);
    Task<AccuracyStatsDto> GetAccuracyStatsAsync(string? gameType = null);
}
