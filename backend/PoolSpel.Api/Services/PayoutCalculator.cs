using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Räknar ut vad ett sparat system gav tillbaka i kronor.
///
/// Okänd utdelning är alltid null och aldrig 0, eftersom 0 betyder att systemet verkligen inte gav något.
/// Vinstbeloppen gäller per vinnande rad till spelets eget radpris. Appen har ingen egen insats per rad
/// (CostSek = antal rader × spelets radpris), så beloppen ska inte räknas upp med radpriset.
/// </summary>
public static class PayoutCalculator
{
    /// <summary>10–13 rätt ger utdelning i både Stryktipset och Europatipset.</summary>
    private const int LowestWinningCount = 10;

    /// <summary>Systemets utdelning, eller null om omgången inte är avgjord eller beloppen är okända.</summary>
    public static decimal? Payout(
        IReadOnlyList<string> correctSigns,
        IReadOnlyList<PrizeDivisionDto> prizes,
        IReadOnlyList<RowResultDto>? rows)
    {
        if (correctSigns.Count == 0 || correctSigns.Contains(OutcomeParser.Missing)) return null;
        if (prizes.Count == 0 || rows is null || rows.Count == 0) return null;

        decimal sum = 0;
        foreach (var group in rows.Where(r => r.CorrectCount >= LowestWinningCount).GroupBy(r => r.CorrectCount))
        {
            var division = prizes.FirstOrDefault(p => CorrectCount(p.Name) == group.Key);
            // Utan vinnare finns inget belopp per rad, så vad en egen vinnande rad hade gett är okänt
            if (division is null || division is { NumberOfWinners: 0, WinAmount: 0 }) return null;
            sum += division.WinAmount * group.Count();
        }
        return sum;
    }

    /// <summary>
    /// Statistik för översikten. Kronorna gäller bara spelade system, och nettot bara dem med känd
    /// utdelning, så att oavgjorda omgångar inte ser ut som förluster.
    /// </summary>
    public static OverviewStatsDto Stats(IReadOnlyList<SystemOverviewDto> systems)
    {
        var results = systems.Where(s => s.Result is not null).Select(s => s.Result!).ToList();
        var played = systems.Where(s => s.IsPlayed).ToList();
        var settled = played.Where(s => s.PayoutSek is not null).ToList();
        var settledCost = settled.Sum(s => s.CostSek);
        var payout = settled.Sum(s => s.PayoutSek!.Value);

        return new OverviewStatsDto(
            BestCorrectCount: results.Count > 0 ? results.Max(r => r.CorrectCount) : 0,
            AverageCorrectCount: results.Count > 0 ? results.Average(r => r.CorrectCount) : 0,
            TotalSpentSek: systems.Sum(s => s.CostSek),
            TotalSystems: systems.Count,
            PlayedSystems: played.Count,
            SettledPlayedSystems: settled.Count,
            PlayedCostSek: played.Sum(s => s.CostSek),
            SettledCostSek: settledCost,
            PayoutSek: payout,
            NetSek: payout - settledCost);
    }

    /// <summary>"13 rätt" → 13. Null om namnet inte börjar med ett tal.</summary>
    private static int? CorrectCount(string name) =>
        int.TryParse(name.Trim().Split(' ')[0], out var count) ? count : null;
}
