using System.Text.Json.Serialization;

namespace PoolSpel.Api.Models;

// DTOs for rounds
public record RoundDto(int Id, string DrawNumber, string GameType, DateTime? RoundDate, string Status, DateTime CreatedAt);
public record UpsertRoundRequest(string DrawNumber, string GameType, DateTime? RoundDate);

// DTOs for saved systems
public record SaveSystemRequest(int RoundId, string Name, int TotalRows, decimal CostSek, List<MatchSelection> Selections, string? AnalysisJson = null);
public record SavedSystemDto(int Id, int RoundId, string Name, int TotalRows, decimal CostSek, DateTime CreatedAt, SystemResultDto? Result);
/// <summary>Ett system som lämnades in utan att sparas. Lagen hämtas av servern.</summary>
public record ManualSystemRequest(int RoundId, List<ManualSelection>? Selections);
public record ManualSelection(int EventNumber, List<string>? SelectedOutcomes);
public record RoundMatchDto(int EventNumber, string HomeTeam, string AwayTeam);
public record SetPlayedRequest([property: JsonRequired] bool Played);

// DTOs for outcomes
public record OutcomeDto(int Id, int RoundId, List<string> CorrectSigns, List<PrizeDivisionDto> PrizeDistribution, DateTime FetchedAt);
public record PrizeDivisionDto(string Name, int NumberOfWinners, decimal WinAmount);
public record PatchEventOutcomeRequest(string Sign);

// DTOs for system results
public record SystemResultDto(int Id, int CorrectCount, int BestRowIndex, List<RowResultDto> RowResults, DateTime CalculatedAt);
public record RowResultDto(int RowIndex, List<string> Outcomes, int CorrectCount);

// DTOs for overview
// PayoutSek/NetSek är null när utdelningen är okänd; 0 är en verklig förlust
public record SystemOverviewDto(
    int Id, string Name, int TotalRows, decimal CostSek, DateTime CreatedAt,
    RoundDto Round, SystemResultDto? Result, List<MatchSelection> Selections,
    bool IsPlayed, decimal? PayoutSek, decimal? NetSek);
// Settled* och PayoutSek/NetSek gäller spelade system med känd utdelning
public record OverviewStatsDto(
    int BestCorrectCount, double AverageCorrectCount, decimal TotalSpentSek, int TotalSystems,
    int PlayedSystems, int SettledPlayedSystems, decimal PlayedCostSek,
    decimal SettledCostSek, decimal PayoutSek, decimal NetSek);
public record OverviewResponseDto(List<SystemOverviewDto> Systems, OverviewStatsDto Stats);

// Manual match overrides — user picks exact outcomes for a match
public record MatchOverride(int EventNumber, List<string> Outcomes);

// Combined optimization response — includes both suggestion and per-match analyses
public record OptimizationResult(SystemSuggestion Suggestion, List<MatchAnalysis> Analyses);

// Model accuracy statistics (backtest on saved analyses with known results)
public record AccuracyStatsDto(
    int TotalRoundsWithResults,
    int TotalMatchesAnalyzed,
    double OverallAccuracy,
    double HighConfidenceAccuracy,
    double PositiveEdgeAccuracy,
    Dictionary<string, OutcomeAccuracyDto> ByOutcome,
    Dictionary<string, SourceScoreDto> SourceScores,     // "final", "market", "poisson", "public"
    List<CalibrationBucketDto> Calibration,
    WeightFitDto? WeightFit,
    ValueBacktestDto? ValueBacktest
);
public record OutcomeAccuracyDto(int Recommended, int Correct, double Accuracy);

/// <summary>Lägre = bättre. RPS är huvudmåttet; "public" är folkets fördelning som baslinje.</summary>
public record SourceScoreDto(int Count, double Rps, double LogLoss, double Brier);

/// <summary>Av alla utfall vi gav sannolikhet [From, To) – hur ofta inträffade de?</summary>
public record CalibrationBucketDto(double From, double To, int Count, double AvgPredicted, double ObservedFrequency);

/// <summary>Bästa vikt för modellen i log-poolen marknad/modell, hittad med rutnätssökning på RPS.</summary>
public record WeightFitDto(int Count, double BestPoissonWeight, double BestRps, double CurrentPoissonWeight, double CurrentRps);

/// <summary>
/// Om man hade spelat varje utfall med värdekvot ≥ 1.2 som "enkelrad":
/// träffar × (1 / folkets andel) är ett grovt mått på hur väl värdet faktiskt betalade sig.
/// AvgPayoutIndex &gt; 1 = utfallen vi pekade ut som värde vann oftare än folket trodde.
/// </summary>
public record ValueBacktestDto(int Picks, int Hits, double HitRate, double AvgPublicShare, double AvgPayoutIndex);
