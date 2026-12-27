using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IOutcomeService
{
    Task<OutcomeDto> FetchAndStoreOutcomeAsync(int roundId);
    Task<OutcomeDto?> GetOutcomeAsync(int roundId);
    Task<OutcomeDto> PatchEventOutcomeAsync(int roundId, int eventNumber, string sign);
    /// <summary>Settles a system that was saved after its round. Does nothing until all signs are known.</summary>
    Task SettleSystemAsync(int systemId);
}
