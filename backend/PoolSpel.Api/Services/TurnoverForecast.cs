namespace PoolSpel.Api.Services;

/// <summary>En avgjord omgång. Unpaid = vinstgrupper (antal rätt) som inte betalades ut.</summary>
public record PastDraw(string Game, int Number, DateTime CloseTime, double Turnover, List<int> Unpaid);

/// <summary>
/// Vad vi vet om en öppen omgångs pott.
/// </summary>
/// <param name="CurrentTurnover">Omsättningen just nu.</param>
/// <param name="ExpectedTurnover">Väntad omsättning vid spelstopp. null = för få tidigare omgångar kända.</param>
/// <param name="Rollover">Pengar från förra omgången i potten för 13 rätt. null = den är inte avgjord än.</param>
/// <param name="LogSd">Hur mycket prognosen brukar slå fel (logaritmisk standardavvikelse).</param>
public record PoolForecast(double CurrentTurnover, double? ExpectedTurnover, double? Rollover, double LogSd)
{
    /// <summary>Innan så här stor del är spelad säger folkets fördelning för lite om hur det slutar.</summary>
    public const double EarlyShare = 0.25;

    public bool IsEarly => ExpectedTurnover is { } expected && CurrentTurnover < EarlyShare * expected;
}

/// <summary>Räknar fram väntad omsättning och rullpott ur tidigare omgångar.</summary>
public static class TurnoverForecast
{
    /// <summary>Antal omgångar som medianen räknas på.</summary>
    public const int Rounds = 6;

    private const int MinRounds = 3;

    /// <summary>
    /// Omgångar som liknar den här. Europatipset omsätter ungefär 10 miljoner på helger och 5 på vardagar, så där
    /// räknas de var för sig. Över alla dagar blir medianfelet 35 %, delat 6 % (söndag) och 19 % (vardag).
    /// </summary>
    public static bool IsSimilar(string game, DateTime closeTime, DateTime other) =>
        !IsEuropatips(game) || IsWeekend(closeTime) == IsWeekend(other);

    /// <summary>Medianen av de senaste liknande omgångarna, eller null om för få är kända.</summary>
    public static double? Expected(string game, DateTime closeTime, IEnumerable<PastDraw> past)
    {
        var recent = past
            .Where(p => p.Turnover > 0 && IsSimilar(game, closeTime, p.CloseTime))
            .OrderByDescending(p => p.Number)
            .Take(Rounds)
            .Select(p => p.Turnover)
            .Order()
            .ToList();
        if (recent.Count < MinRounds) return null;
        int mid = recent.Count / 2;
        return recent.Count % 2 == 1 ? recent[mid] : (recent[mid - 1] + recent[mid]) / 2;
    }

    /// <summary>
    /// Pengar som inte betalades ut i förra omgången läggs i potten för 13 rätt. Hade den inte heller någon
    /// med 13 rätt följer även dess egen rullpott med. null om förra omgången inte är känd.
    /// </summary>
    public static double? Rollover(int drawNumber, IReadOnlyCollection<PastDraw> past, PayoutRules rules)
    {
        double sum = 0;
        for (int number = drawNumber - 1; ; number--)
        {
            if (past.FirstOrDefault(p => p.Number == number) is not { } previous)
                return number == drawNumber - 1 ? null : sum;

            sum += previous.Unpaid.Sum(k => rules.DivisionShares.GetValueOrDefault(k)) * rules.ReturnRate * previous.Turnover;
            if (!previous.Unpaid.Contains(rules.DivisionShares.Keys.Max())) return sum;
        }
    }

    /// <summary>Uppmätt i omgångarna juli–december 2026.</summary>
    public static double LogSd(string game, DateTime closeTime) =>
        !IsEuropatips(game) ? 0.28 : IsWeekend(closeTime) ? 0.23 : 0.36;

    // Spelstopp är alltid på dagen eller kvällen, så veckodagen är densamma i UTC och svensk tid
    private static bool IsWeekend(DateTime time) => time.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static bool IsEuropatips(string game) => game.Equals("europatipset", StringComparison.OrdinalIgnoreCase);
}
