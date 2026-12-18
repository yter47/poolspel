using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IOutcomeService
{
    Task<OutcomeDto> FetchAndStoreOutcomeAsync(int roundId);
    Task<OutcomeDto?> GetOutcomeAsync(int roundId);
    Task<OutcomeDto> PatchEventOutcomeAsync(int roundId, int eventNumber, string sign);
}
