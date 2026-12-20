using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IAnalysisService
{
    /// <summary>
    /// Analyserar en omgång med hjälp av Claude AI och returnerar matchanalyser.
    /// </summary>
    Task<List<MatchAnalysis>> AnalyzeDrawAsync(Draw draw, List<MatchStats?> stats);

    /// <summary>
    /// Hur Claude-steget gick i senaste AnalyzeDrawAsync (tjänsten är scoped, alltså per anrop):
    /// "ok", "off" (avstängd/ingen nyckel), "no-credits" (saldo slut eller utgiftsgräns nådd),
    /// "auth" (nyckeln fungerar inte), "refused" eller "error".
    /// </summary>
    string ClaudeStatus { get; }
}
