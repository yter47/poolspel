namespace PoolSpel.Api.Models;

/// <summary>
/// En liga i Oddsets fotbollsutbud. Path används i listView-anropet.
/// EventCount räknar även långtidsspel; MatchCount är antalet kommande matcher (null = inte kontrollerat).
/// </summary>
public record OddsetLeague(string Path, string Name, string Country, int EventCount, bool Popular, int? MatchCount = null);

/// <summary>Kommande match med 1X2-odds (decimalodds, null om spelet saknas).</summary>
public record OddsetEvent(
    long Id,
    string HomeTeam,
    string AwayTeam,
    DateTime Start,
    string League,
    decimal? OddsHome,
    decimal? OddsDraw,
    decimal? OddsAway);

/// <summary>
/// Ett spelbart utfall med odds och sannolikheter.
///
///   MarketProbability – Oddsets egen bedömning utan marginal
///   ModelProbability  – Dixon-Coles på statistik (null om statistik saknas)
///   SharpProbability  – skarp marknad (Betfair-börsen/Pinnacle) utan marginal, när den finns
///   Probability       – vår bedömning: den skarpa marknaden om den finns, annars
///                       logaritmisk pool av Oddset och modell
///   Ev                – förväntad avkastning per insatt krona (0,05 = +5 %)
///
/// För "Pengarna tillbaka vid oavgjort" är Probability chansen att inte förlora insatsen,
/// och Ev räknar oavgjort som insatsen tillbaka.
/// </summary>
public record OddsetSelection(
    string Id,
    string Market,
    string Label,
    string Kind,
    decimal Odds,
    double MarketProbability,
    double? ModelProbability,
    double Probability,
    double Ev,
    double? SharpProbability = null);

public record OddsetPick(
    OddsetSelection Selection,
    string Source,          // "claude" eller "model"
    double Probability,     // Claudes bedömning (begränsad nära vår), annars vår
    double Ev,
    string Confidence,      // "high" | "medium" | "low"
    string Reasoning);

public record OddsetMatchAnalysis(
    long EventId,
    string HomeTeam,
    string AwayTeam,
    DateTime Start,
    string League,
    double LambdaHome,      // förväntade mål enligt vår blandning
    double LambdaAway,
    double? ModelLambdaHome,
    double? ModelLambdaAway,
    string? DataSource,
    List<OddsetSelection> Candidates,
    List<OddsetSelection> Scorers,
    OddsetPick? Pick,
    string? SharpSource = null,      // t.ex. "Betfair-börsen"; null = inga skarpa odds för matchen
    DateTime? SharpUpdated = null,
    string? SharpNote = null);       // varför skarpa odds saknas
