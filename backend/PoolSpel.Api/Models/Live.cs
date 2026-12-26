namespace PoolSpel.Api.Models;

/// <summary>En spelad kupong medan matcherna pågår.</summary>
/// <param name="CorrectNow">Rätt på bästa raden om alla påbörjade matcher slutade så här.</param>
/// <param name="MaxPossible">Högsta antal rätt som fortfarande går att få.</param>
/// <param name="FetchedAt">När ställningen hämtades. null = den har inte gått att hämta.</param>
/// <param name="Stale">true = senaste hämtningen misslyckades, så ställningen kan vara gammal.</param>
public record LiveCoupon(
    int SystemId, string Name, string Game, string DrawNumber, decimal CostSek,
    int CorrectNow, int MaxPossible, int Started, int Finished,
    DateTime? FetchedAt, bool Stale, List<LiveCouponMatch> Matches);

/// <param name="State">"waiting", "live" eller "finished".</param>
/// <param name="Status">Källans text, t.ex. "Slut" eller "Uppskjuten".</param>
/// <param name="Sign">Tecknet som ställningen ger just nu, null om matchen inte har börjat.</param>
public record LiveCouponMatch(
    int EventNumber, string HomeTeam, string AwayTeam, DateTime? Start,
    string State, string? Status, int? HomeScore, int? AwayScore, string? Sign, List<string> Selected);

/// <summary>Ställningen i en match, som Svenska Spel visar den.</summary>
public record LiveScore(int EventNumber, DateTime? Start, string State, string? Status, int? Home, int? Away)
{
    public string? Sign => Home is { } h && Away is { } a ? h > a ? "1" : h == a ? "X" : "2" : null;
}

/// <summary>
/// Något användaren kan ha glömt.
/// "closing" = omgången stänger snart och inget system är markerat som spelat,
/// "unmarked" = omgången har stängt och inget av de sparade systemen är markerat,
/// "results" = spel i Speldagboken vars match bör vara slut men som saknar resultat.
/// </summary>
/// <param name="Count">Antal sparade system, eller antal spel för "results".</param>
public record TodoItem(string Kind, string Key, int Count, string? Game = null, string? DrawNumber = null, DateTime? CloseTime = null);
