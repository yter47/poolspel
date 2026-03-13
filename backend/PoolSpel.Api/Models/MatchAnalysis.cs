namespace PoolSpel.Api.Models;

/// <summary>
/// Analys av en enskild match, genererad av Claude AI baserat på statistik.
/// </summary>
public record MatchAnalysis(
    int EventNumber,
    string HomeTeam,
    string AwayTeam,
    AnalysisProbability PublicDistribution,
    AnalysisProbability StatisticalProbability,
    ValueEdge ValueEdge,
    string Recommendation,    // "1", "X" eller "2"
    string Confidence,        // "low", "medium" eller "high"
    string Reasoning
);

/// <summary>
/// Sannolikhetsfördelning i procent (0–100).
/// </summary>
public record AnalysisProbability(double Home, double Draw, double Away);
