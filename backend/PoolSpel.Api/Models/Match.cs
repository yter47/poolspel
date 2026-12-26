namespace PoolSpel.Api.Models;

/// <summary>
/// Representerar en match i en omgång med odds och fördelning.
/// </summary>
/// <param name="Lottery">
/// Satt för en struken match vars tecken lottas: chansen för varje tecken i lottningen, i valfri skala.
/// Matchen räknas ändå på kupongen, så 13 rätt är fortfarande möjligt.
/// </param>
public record Match(
    int EventNumber,
    string HomeTeam,
    string AwayTeam,
    DateTime StartTime,
    Odds Odds,
    Distribution? Distribution,
    Distribution? Lottery = null
);

/// <summary>
/// Odds för de tre utfall: hemmaseger (1), oavgjort (X), bortaseger (2).
/// </summary>
public record Odds(decimal Home, decimal Draw, decimal Away);

/// <summary>
/// Spelarfördelning i procent för de tre utfall.
/// </summary>
public record Distribution(decimal Home, decimal Draw, decimal Away);
