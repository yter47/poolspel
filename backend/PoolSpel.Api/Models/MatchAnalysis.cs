namespace PoolSpel.Api.Models;

/// <summary>
/// Analys av en enskild match.
///
/// Flöde:
///   MarketProbability  = oddsen utan spelbolagets marginal (potensmetoden)
///   PoissonProbability = Dixon-Coles-modell på xG/mål (null om data saknas)
///   ClaudeAdjustment   = Claudes begränsade justering i procentenheter (null om Claude inte användes)
///   StatisticalProbability = log-pool(marknad, modell) + Claude-justering → slutlig sannolikhet
///
/// ValueEdge  = slutlig sannolikhet − folkets andel (procentenheter)
/// ValueRatio = slutlig sannolikhet / folkets andel (1.0 = rättvist spelat, &gt; 1 = underspelat)
/// </summary>
/// <param name="DrawnByLot">Matchen är struken och tecknet lottas. Sannolikheterna är då lottningens och kända exakt.</param>
public record MatchAnalysis(
    int EventNumber,
    string HomeTeam,
    string AwayTeam,
    AnalysisProbability PublicDistribution,
    AnalysisProbability StatisticalProbability,
    AnalysisProbability? MarketProbability,
    AnalysisProbability? PoissonProbability,
    ModelDetails? Model,
    AnalysisProbability? ClaudeAdjustment,
    ValueEdge ValueEdge,
    ValueRatio ValueRatio,
    string Recommendation,    // "1", "X" eller "2" – mest sannolika utfallet
    string ValuePick,         // utfallet med högst värdekvot (bland rimliga utfall)
    string Confidence,        // "low", "medium" eller "high" – härleds från sannolikheterna
    string Reasoning,
    bool DrawnByLot = false
);

/// <summary>
/// Sannolikhetsfördelning (0–1 skala).
/// </summary>
public record AnalysisProbability(double Home, double Draw, double Away);

/// <summary>Detaljer från Dixon-Coles-modellen.</summary>
public record ModelDetails(
    double LambdaHome,
    double LambdaAway,
    string DataSource,
    double SampleSize,
    double? Overround      // spelbolagets marginal, t.ex. 0.07
);
