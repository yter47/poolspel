using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface ISystemService
{
    /// <summary>
    /// Optimerar ett fullt system inom radbudgeten.
    /// </summary>
    /// <param name="overrides">Manuella val – exakta tecken per match (låsta i optimeringen).</param>
    /// <param name="risk">0–1. null = välj automatiskt den nivå som ger högst förväntad återbetalning
    /// (kräver pott), annars 0.7.</param>
    /// <param name="pool">Omgångens pott för EV-beräkning (null = bara sannolikheter).</param>
    SystemSuggestion OptimizeSystem(
        List<MatchAnalysis> analyses,
        int maxRows,
        List<MatchOverride>? overrides = null,
        double? risk = null,
        PoolContext? pool = null);
}
