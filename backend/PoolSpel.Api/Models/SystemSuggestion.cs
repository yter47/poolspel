namespace PoolSpel.Api.Models;

/// <summary>
/// Resultatet av systemoptimeringsalgoritmen (Kelly-kriteriet).
/// </summary>
public record SystemSuggestion(
    List<MatchSelection> Selections,
    int TotalRows,
    decimal ExpectedValue,
    string Summary
);

/// <summary>
/// Valt utfall för en match i systemet.
/// </summary>
public record MatchSelection(
    int EventNumber,
    string HomeTeam,
    string AwayTeam,
    List<string> SelectedOutcomes,   // t.ex. ["1", "X"] om garderad
    bool IsGardered,
    double KellyValue
);
