namespace PoolSpel.Api.Models;

/// <summary>
/// Statistik för en specifik match (football-data.co.uk eller API-Football).
/// </summary>
public record MatchStats(
    string HomeTeam,
    string AwayTeam,
    string HomeForm,           // t.ex. "WWDLW" – senaste 5 matcher (alla arenor)
    string AwayForm,
    string HomeFormHome,       // Form enbart i hemmamatcher (senaste 10 matcherna filtrerade)
    string AwayFormAway,       // Form enbart i bortamatcher
    List<H2HResult> HeadToHead,
    double HomeXgAvg,          // xG-snitt (attack) i de senaste matcherna där xG finns – 0 om saknas
    double AwayXgAvg,
    double HomeXgAgainst,      // xG mot (försvar – lägre = bättre) – 0 om saknas
    double AwayXgAgainst,
    int? HomeLeaguePosition,
    int? AwayLeaguePosition,
    int? HomeInjuries,         // null = okänt (källan saknar skadedata)
    int? AwayInjuries,
    TeamStrengthInput? Strength = null,  // Indata till Dixon-Coles-modellen (null = otillräcklig data)
    MatchCounts? Counts = null,          // Förväntade hörnor, kort och skott på mål (null = saknas)
    string? Source = null,               // Datakälla, t.ex. "football-data.co.uk"
    DateTime? DataUntil = null           // Senaste matchen i underlaget
);

/// <summary>Förväntat antal för hemma- resp. bortalaget i den här matchen.</summary>
public record CountExpectation(double Home, double Away)
{
    public double Total => Home + Away;
}

/// <summary>
/// Förväntade hörnor, kort (gula + röda) och skott på mål, skattade ur lagens säsongssnitt
/// relativt ligasnittet (anfall × motståndarens försvar, krympt mot 1).
/// </summary>
public record MatchCounts(CountExpectation? Corners, CountExpectation? Cards, CountExpectation? ShotsOnTarget);

public record H2HResult(
    DateTime Date,
    string HomeTeam,
    string AwayTeam,
    int HomeGoals,
    int AwayGoals
);

/// <summary>
/// Förväntade mål per match, redan viktade (krympta mot ligasnittet) och arena-specifika.
///
///   HomeScored   = hemmalagets förväntade gjorda mål per hemmamatch
///   HomeConceded = hemmalagets förväntade insläppta mål per hemmamatch
///   AwayScored   = bortalagets förväntade gjorda mål per bortamatch
///   AwayConceded = bortalagets förväntade insläppta mål per bortamatch
///   LeagueHomeGoals / LeagueAwayGoals = ligans snitt för hemma- resp. bortalag
///
/// DataSource beskriver vilka källor som användes ("xg", "goals", "season", "prior").
/// SampleSize = effektivt antal matcher bakom skattningen (exkl. priorn).
/// </summary>
public record TeamStrengthInput(
    double HomeScored,
    double HomeConceded,
    double AwayScored,
    double AwayConceded,
    double LeagueHomeGoals,
    double LeagueAwayGoals,
    string DataSource,
    double SampleSize
);
