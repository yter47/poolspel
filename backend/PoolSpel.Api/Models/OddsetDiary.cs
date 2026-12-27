namespace PoolSpel.Api.Models;

public record SaveOddsetBetRequest(string ClientKey, string Bookmaker, decimal StakePerRow, List<int> Sizes, List<SaveOddsetLeg> Legs);

public record SaveOddsetLeg(
    long EventId, string SelectionId, string HomeTeam, string AwayTeam, string League, DateTime Start,
    string Market, string Label, string Kind, decimal Odds, double Probability,
    string? LeaguePath = null, string? EnglishHome = null, string? EnglishAway = null,
    string? SharpKey = null, double? SharpFairOdds = null, string? SharpSource = null, DateTime? SharpAt = null,
    string? NewsVerdict = null, string? NewsReason = null, string? NewsSource = null, DateTime? NewsCheckedAt = null);

/// <summary>Kupong som skrivs in för hand, t.ex. i efterhand. Start är matchens avspark.</summary>
public record SaveManualBetRequest(string ClientKey, string Bookmaker, decimal StakePerRow, List<int> Sizes, List<SaveManualLeg> Legs);
public record SaveManualLeg(string HomeTeam, string AwayTeam, string Label, DateTime Start, decimal Odds, string? Result = null);

public record UpdateOddsetBetRequest(string Bookmaker, decimal StakePerRow, List<int> Sizes, List<UpdateOddsetLeg> Legs);
public record UpdateOddsetLeg(int Id, decimal Odds);

/// <summary>Result: "won", "lost", "void", "refund" eller null (öppna spelet igen).</summary>
public record SetOddsetResultsRequest(List<SetOddsetResult> Results);
public record SetOddsetResult(int LegId, string? Result);

public record OddsetBetLegDto(
    int Id, long EventId, string HomeTeam, string AwayTeam, string League, DateTime Start,
    string Market, string Label, string Kind, decimal Odds, double? Probability,
    double? SharpFairOdds, string? SharpSource, DateTime? SharpAt,
    string? NewsVerdict, string? NewsReason, string? NewsSource, DateTime? NewsCheckedAt,
    string? Result, bool CanRefund,
    string ClosingStatus,            // se ClosingLine
    string? ClosingNote,
    double? ClosingFairOdds, string? ClosingSource, DateTime? ClosingAt, int? ClosingMinutesBefore,
    double? Clv,                     // bara mot ett riktigt stängningspris
    double? EarlyClv);               // mot ett tidigare pris – ingår inte i snittet

public record OddsetBetDto(
    int Id, string Bookmaker, DateTime PlacedAt, decimal StakePerRow, List<int> Sizes, int Rows, decimal TotalStake,
    bool Settled, int UndecidedRows,
    decimal PayoutSoFar,             // rader som redan är avgjorda
    decimal DecidedStake,            // insatsen på samma rader
    decimal? Payout, decimal? Net,   // null tills alla rader är avgjorda
    List<OddsetBetLegDto> Legs);

/// <summary>Stängningsvärde för spel vars match har startat. Ogiltiga spel räknas inte.</summary>
public record ClosingLineSummary(
    double? Average, int Count, int Matches, int Beat,
    int Early,          // bara ett tidigare pris
    int Missed,         // källan täcker spelet men inget pris hann hämtas
    int NotCovered,     // källan har inte ligan eller marknaden
    int Pending);       // matchen har inte startat

/// <summary>Automatiska hämtningar hos odds-API:t. Remaining = null när saldot är okänt.</summary>
public record ClosingBudget(bool Configured, int CreditsThisMonth, int MonthlyMax, int Reserve, int? Remaining);

public record OddsetDiarySummary(
    int SettledBets, decimal Stake, decimal Payout, decimal Net, int OpenBets, decimal OpenStake,
    ClosingLineSummary ClosingLine);

public record OddsetDiaryDto(List<OddsetBetDto> Bets, OddsetDiarySummary Summary, ClosingBudget Budget);
