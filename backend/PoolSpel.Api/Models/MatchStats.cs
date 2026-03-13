namespace PoolSpel.Api.Models;

/// <summary>
/// Statistik hämtad från API-Football för en specifik match.
/// </summary>
public record MatchStats(
    string HomeTeam,
    string AwayTeam,
    string HomeForm,           // t.ex. "WWDLW" – senaste 5 matcher
    string AwayForm,
    List<H2HResult> HeadToHead,
    double HomeXgAvg,          // xG-snitt senaste 5 matcher
    double AwayXgAvg,
    int? HomeLeaguePosition,
    int? AwayLeaguePosition,
    int HomeInjuries,
    int AwayInjuries
);

public record H2HResult(
    DateTime Date,
    string HomeTeam,
    string AwayTeam,
    int HomeGoals,
    int AwayGoals
);
