using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Bestämmer när en omgång ska rättas automatiskt. Försöken glesnar med tiden och tar slut,
/// så att en omgång som aldrig blir komplett inte frågas om för evigt.
/// </summary>
public static class SettlementPlanner
{
    /// <summary>Tid efter spelstopp. Matcherna spelas till sent på kvällen, så det första försöket väntar.</summary>
    public static readonly IReadOnlyList<TimeSpan> Stages =
        new[] { 8, 14, 24, 48, 72, 120, 168, 240, 336 }.Select(h => TimeSpan.FromHours(h)).ToList();

    /// <summary>En omgång som hittas sent, t.ex. efter semestern, får ändå så här många försök.</summary>
    public const int MinAttempts = 3;
    public static readonly TimeSpan LateRetryInterval = TimeSpan.FromDays(1);

    /// <summary>Äldre omgångar hämtas bara med knappen, så att första starten inte laddar ner historik.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(60);

    private static readonly string[] Divisions = ["13 rätt", "12 rätt", "11 rätt", "10 rätt"];

    /// <summary>Alla tecken och belopp för 10–13 rätt är kända.</summary>
    public static bool IsComplete(IReadOnlyList<string> signs, IReadOnlyList<PrizeDivisionDto> prizes) =>
        signs.Count > 0
        && !signs.Contains(OutcomeParser.Missing)
        && Divisions.All(d => prizes.Any(p => p.Name == d))
        // Bara nollor betyder att utdelningen inte är uträknad än
        && prizes.Any(p => p.WinAmount > 0);

    /// <summary>När nästa försök ska göras (kan ha passerat), eller null när det är dags att ge upp.</summary>
    public static DateTime? NextAttempt(DateTime closeTime, DateTime? lastAttempt, int attempts)
    {
        if (lastAttempt is not { } last) return closeTime + Stages[0];
        return Stages.Select(s => (DateTime?)(closeTime + s)).FirstOrDefault(t => t > last)
            ?? (attempts < MinAttempts ? last + LateRetryInterval : null);
    }
}
