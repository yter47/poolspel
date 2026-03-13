namespace PoolSpel.Api.Models;

/// <summary>
/// Representerar en match i en omgång med odds och fördelning.
/// </summary>
public record Match(
    int EventNumber,
    string HomeTeam,
    string AwayTeam,
    DateTime StartTime,
    Odds Odds,
    Distribution? Distribution
);

/// <summary>
/// Odds för de tre utfall: hemmaseger (1), oavgjort (X), bortaseger (2).
/// </summary>
public record Odds(decimal Home, decimal Draw, decimal Away);

/// <summary>
/// Spelarfördelning i procent för de tre utfall.
/// </summary>
public record Distribution(decimal Home, decimal Draw, decimal Away);
