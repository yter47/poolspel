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
/// Allt om återbetalningen är null när det inte går att räkna ut eller är för tidigt att visa
/// (se <see cref="ReturnNote"/>).
/// </summary>
/// <param name="ExpectedRoi">Mittvärdet. Visa hellre RoiLow–RoiHigh.</param>
/// <param name="TurnoverSek">Omsättningen som potten räknas på, normalt den väntade vid spelstopp.</param>
/// <param name="ProfitChance">Chansen att få tillbaka mer än insatsen.</param>
/// <param name="RoiWithoutTop">Som ExpectedRoi, men utan utdelningen för 13 rätt.</param>
/// <param name="RolloverSek">Pengar från förra omgången i 13-rättspotten. null = inte känt än.</param>
/// <param name="ReturnNote">"early" = för lite är spelat, "no-history" = väntad omsättning saknas. null = siffrorna visas.</param>
/// <param name="MissingMatches">Matcher som saknas i omgången. De räknas som ett gissat tecken var.</param>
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
    Dictionary<string, double>? ExpectedReturnByDivision,
    double? ProfitChance = null,
    double? RoiWithoutTop = null,
    double? RoiLow = null,
    double? RoiHigh = null,
    double? CurrentTurnoverSek = null,
    double? RolloverSek = null,
    string? ReturnNote = null,
    int MissingMatches = 0
);
