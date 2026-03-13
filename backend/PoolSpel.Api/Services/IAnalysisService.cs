using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IAnalysisService
{
    /// <summary>
    /// Analyserar en omgång med hjälp av Claude AI och returnerar matchanalyser.
    /// </summary>
    Task<List<MatchAnalysis>> AnalyzeDrawAsync(Draw draw, List<MatchStats?> stats);
}
