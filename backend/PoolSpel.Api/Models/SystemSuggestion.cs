namespace PoolSpel.Api.Models;

/// <summary>
/// Resultatet av systemoptimeringen.
/// </summary>
/// <param name="RiskUsed">0 = maximera värde (skrällar), 1 = maximera chansen till 13 rätt.</param>
/// <param name="RiskAuto">true = risknivån valdes automatiskt för högst förväntad återbetalning.</param>
public record SystemSuggestion(
    List<MatchSelection> Selections,
    int TotalRows,
    decimal CostSek,
    SystemMetrics Metrics,
    double RiskUsed,
    bool RiskAuto,
    string Summary
);

/// <summary>
/// Valt utfall för en match i systemet.
/// </summary>
/// <param name="CoverageProbability">Sannolikheten att rätt tecken finns med.</param>
/// <param name="ValueIndex">Snittlig värdekvot p/folket för de valda tecknen (1.0 = rättvist spelat).</param>
public record MatchSelection(
    int EventNumber,
    string HomeTeam,
    string AwayTeam,
    List<string> SelectedOutcomes,   // t.ex. ["1", "X"] om garderad
    bool IsGardered,
    bool IsLocked,                   // true = användaren har låst som spik
    double CoverageProbability,
    double ValueIndex
);

/// <summary>
/// Nyckeltal för ett system. P13 m.fl. avser systemets bästa rad.
/// ExpectedReturnSek är null när omsättningen inte är känd.
/// </summary>
public record SystemMetrics(
    double P13,
    double P12Plus,
    double P11Plus,
    double P10Plus,
    double ExpectedBestCorrect,
    double CostSek,
    double? ExpectedReturnSek,
    double? ExpectedRoi,
    double? TurnoverSek,
    int Simulations,
    Dictionary<string, double>? ExpectedReturnByDivision
);
