using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IRoundService
{
    Task<RoundDto> UpsertRoundAsync(UpsertRoundRequest request);
    Task<List<RoundDto>> GetRoundsAsync(string? gameType = null);
    Task<RoundDto?> GetRoundAsync(int id);
    Task MarkRoundClosedAsync(int id);
}
