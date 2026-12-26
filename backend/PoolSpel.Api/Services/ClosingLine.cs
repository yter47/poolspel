using PoolSpel.Api.Data.Entities;

namespace PoolSpel.Api.Services;

/// <summary>
/// Stängningsvärde (closing line value): odds taget / rättvist odds strax före avspark − 1.
/// Plus betyder att oddset var bättre än den skarpa marknadens slutliga pris utan marginal.
/// </summary>
public static class ClosingLine
{
    /// <summary>Ett äldre pris än så här före avspark kallas aldrig stängningspris.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);

    public const string Closing = "closing";         // pris högst 15 min före avspark
    public const string Early = "early";             // matchen har startat, bara ett äldre pris finns
    public const string Pending = "pending";         // matchen har inte startat
    public const string Missed = "missed";           // täcks av källan, men inget pris före avspark
    public const string NoLeague = "no-league";      // källan täcker inte ligan
    public const string NoMarket = "no-market";      // källan har inte marknaden

    public const string Manual = "manual";           // inskrivet för hand, inget pris att jämföra med

    /// <summary>Spelform för spel som skrivs in för hand.</summary>
    public const string ManualKind = "manual";

    public const string NoteMatchMissing = "match-missing";
    public const string NoteLineMissing = "line-missing";
    public const string NoteNotNewer = "not-newer";  // bara samma pris som när spelet sparades
    public const string NoteBudget = "budget";
    public const string NoteReserve = "reserve";
    public const string NoteCreditsUnknown = "credits-unknown";
    public const string NoteFetchFailed = "fetch-failed";

    public static double Value(decimal oddsTaken, double fairOdds) => (double)oddsTaken / fairOdds - 1;

    public static bool HasClosingPrice(OddsetBetLegEntity leg) =>
        leg.ClosingFairOdds is not null && leg.ClosingAt is { } at && at < leg.Start && leg.Start - at <= MaxAge;

    public static string Status(OddsetBetLegEntity leg, DateTime now)
    {
        if (leg.Kind == ManualKind) return Manual;
        if (leg.SharpKey is null) return NoMarket;
        if (!SharpOddsService.SportKeys.ContainsKey(leg.LeaguePath)) return NoLeague;
        if (now < leg.Start) return Pending;
        if (HasClosingPrice(leg)) return Closing;
        return leg.ClosingFairOdds is not null && leg.ClosingAt < leg.Start ? Early : Missed;
    }
}
