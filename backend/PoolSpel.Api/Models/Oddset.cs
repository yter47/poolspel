namespace PoolSpel.Api.Models;

/// <summary>
/// En liga i Oddsets fotbollsutbud. Path används i listView-anropet.
/// EventCount räknar även långtidsspel; MatchCount är antalet kommande matcher (null = inte kontrollerat).
/// Sharp = ligan täcks av börsoddsen (värdesökning mot Betfair/Pinnacle).
/// </summary>
public record OddsetLeague(string Path, string Name, string Country, int EventCount, bool Popular, int? MatchCount = null,
    bool Sharp = false);

/// <summary>Ett plusspel som Claude ska nyhetskolla.</summary>
public record NewsCheckBet(
    long EventId, string SelectionId, string HomeTeam, string AwayTeam, string League, DateTime Start,
    string Market, string Label, double Odds, double Probability, double? SharpProbability, double Ev,
    DateTime? SharpUpdated = null);

/// <summary>Claudes bedömning av ett spel: "ok", "warning", "avoid", "no-source" (ingen aktuell källa hittades)
/// eller "unknown" (hann inte kollas).</summary>
public record NewsVerdict(long EventId, string SelectionId, string Verdict, string Reason, string? Source, DateTime CheckedAt);

public record NewsCheckResult(
    List<NewsVerdict> Verdicts,
    string ClaudeStatus,     // "ok", "off", "no-credits", "auth", "refused", "error"
    int Searches,            // webbsökningar i den här körningen (0 om allt kom från cachen)
    double? CostUsd);        // uppskattad kostnad, null om modellens pris är okänt

/// <summary>Resultat av en värdesökning över flera ligor och en tidsperiod.</summary>
public record OddsetScanResult(
    List<OddsetMatchAnalysis> Analyses,
    int MatchesInPeriod,     // matcher i perioden i de valda ligorna
    int MatchesScanned,      // varav analyserade (högst OddsetService.MaxScanEvents)
    int? SharpRemaining);    // anrop kvar denna månad hos odds-API:t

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

/// <summary>Odds och värde för ett spel hos ett bolag ("oddset", "betmgm", "leovegas", "unibet", "expekt").</summary>
public record BookmakerPrice(string Bookmaker, decimal Odds, double Ev);

/// <summary>
/// Ett spelbart utfall med odds och sannolikheter.
/// Odds och Ev gäller Oddset; Prices har alla bolag som erbjuder spelet, Oddset inräknat.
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
    double? SharpProbability = null,
    string? SharpKey = null,         // utfallet hos den skarpa källan (se SharpSelection), null = saknas där
    double? SharpFairOdds = null,    // odds där spelet varken går plus eller minus enligt källan
    string? SharpSource = null,
    DateTime? SharpUpdated = null,
    List<BookmakerPrice>? Prices = null);

public record OddsetPick(
    OddsetSelection Selection,
    string Source,          // "claude" eller "model"
    double Probability,     // vår bedömning, även när Claude valde spelet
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
    string? SharpNote = null,        // varför skarpa odds saknas
    string? LeaguePath = null,       // Kambis sökväg, t.ex. england/premier_league
    string? EnglishHome = null,
    string? EnglishAway = null,
    List<string>? MissingBookmakers = null, // bolag som svarade men inte har matchen
    List<string>? FailedBookmakers = null); // bolag vars odds inte gick att hämta för matchen
