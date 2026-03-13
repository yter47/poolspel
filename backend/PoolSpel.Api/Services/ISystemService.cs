using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface ISystemService
{
    /// <summary>
    /// Optimerar ett system baserat på Kelly-kriteriet.
    /// </summary>
    SystemSuggestion OptimizeSystem(List<MatchAnalysis> analyses, int maxRows);
}
