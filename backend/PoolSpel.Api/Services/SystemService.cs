using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Optimerar systemspel med Kelly-kriteriet.
///
/// Kelly-kriteriet bestämmer hur stor andel av bankrollen man ska satsa
/// givet sin edge mot marknaden. Här används det för att PRIORITERA
/// garderingar: matcher med högst Kelly-värde ger mest värde att gardera.
///
/// Kelly = (p * b - (1 - p)) / b
///   p = statistisk sannolikhet (vår estimerade chans)
///   b = nettoodds = (1 / publikandel) - 1
/// </summary>
public class SystemService : ISystemService
{
    private readonly ILogger<SystemService> _logger;

    public SystemService(ILogger<SystemService> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public SystemSuggestion OptimizeSystem(List<MatchAnalysis> analyses, int maxRows)
    {
        _logger.LogInformation("Optimerar system med {MatchCount} matcher, max {MaxRows} rader", analyses.Count, maxRows);

        // Steg 1: Hitta bästa kombinationen av helgarderingar (×3) och dubbelgarderingar (×2).
        // Mål: maximera antal garderingar och utnyttja radantalet maximalt.
        var (helCount, doubleCount) = FindBestCombination(maxRows, analyses.Count);
        int totalRows = (int)(Math.Pow(3, helCount) * Math.Pow(2, doubleCount));

        _logger.LogInformation(
            "{Hel} helgarderingar + {Double} dubbelgarderingar → {Rows} rader (max {MaxRows})",
            helCount, doubleCount, totalRows, maxRows);

        // Steg 2: Ranka matcher efter hur osäkra de är – osäkrast match får helgardering
        var ranked = analyses
            .Select(a => new { Analysis = a, KellyValue = ComputeKelly(a), Score = ComputeGarderingScore(a) })
            .OrderByDescending(x => x.Score)
            .ToList();

        // Steg 3: Tilldela helgardering → dubbelgardering → enkelt val
        var helEvents    = ranked.Take(helCount).Select(x => x.Analysis.EventNumber).ToHashSet();
        var doubleEvents = ranked.Skip(helCount).Take(doubleCount).Select(x => x.Analysis.EventNumber).ToHashSet();

        var kellyByEvent = ranked.ToDictionary(x => x.Analysis.EventNumber, x => x.KellyValue);

        // Steg 4: Bygg selections
        var selections = analyses.Select(a =>
        {
            bool isHel    = helEvents.Contains(a.EventNumber);
            bool isDouble = doubleEvents.Contains(a.EventNumber);

            var selectedOutcomes = isHel
                ? new List<string> { "1", "X", "2" }
                : isDouble
                    ? GetTopTwoOutcomes(a)
                    : [a.Recommendation];

            return new MatchSelection(
                EventNumber: a.EventNumber,
                HomeTeam: a.HomeTeam,
                AwayTeam: a.AwayTeam,
                SelectedOutcomes: selectedOutcomes,
                IsGardered: isHel || isDouble,
                KellyValue: Math.Round(kellyByEvent[a.EventNumber], 4)
            );
        }).ToList();

        // Steg 5: Förväntat värde = snitt av positiva Kelly-värden
        var expectedValue = (decimal)kellyByEvent.Values
            .Where(k => k > 0)
            .DefaultIfEmpty(0)
            .Average();

        var summary = BuildSummary(selections, totalRows, helCount, doubleCount);
        return new SystemSuggestion(selections, totalRows, Math.Round(expectedValue, 4), summary);
    }

    /// <summary>
    /// Hittar den kombination av helgarderingar (h) och dubbelgarderingar (d) som:
    /// 1. Ger flest totala garderingar (h + d)
    /// 2. Håller sig inom maxRows: 3^h × 2^d ≤ maxRows
    /// 3. Vid lika antal garderingar föredras fler helgarderingar (bättre täckning)
    ///
    /// Exempel:
    ///   96 rader  → h=1, d=5 → 3 × 32 = 96 rader, 6 garderingar
    ///   192 rader → h=1, d=6 → 3 × 64 = 192 rader, 7 garderingar
    ///   128 rader → h=0, d=7 → 1 × 128 = 128 rader, 7 garderingar
    /// </summary>
    private static (int helCount, int doubleCount) FindBestCombination(int maxRows, int matchCount)
    {
        int bestTotal = 0, bestHel = 0, bestDouble = 0;

        // Prova 0 till max möjliga helgarderingar (3^6 = 729, rimlig övre gräns)
        int maxPossibleHel = Math.Min(matchCount, 6);

        for (int h = 0; h <= maxPossibleHel; h++)
        {
            double helFactor = Math.Pow(3, h);
            if (helFactor > maxRows) break;

            double remaining = maxRows / helFactor;
            int d = (int)Math.Floor(Math.Log2(remaining));
            d = Math.Min(d, matchCount - h); // Kan inte gardera fler matcher än som finns
            if (d < 0) d = 0;

            // Säkerhetskontroll – avrundningsfel kan ge för många rader
            while (Math.Pow(3, h) * Math.Pow(2, d) > maxRows && d > 0) d--;

            int total = h + d;

            // Välj om: fler garderingar totalt, eller lika men fler helgarderingar
            if (total > bestTotal || (total == bestTotal && h > bestHel))
            {
                bestTotal  = total;
                bestHel    = h;
                bestDouble = d;
            }
        }

        return (bestHel, bestDouble);
    }

    // ---------------------------------------------------------------------------
    // Privata hjälpmetoder
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Beräknar hur värd en match är att gardera.
    /// Poängen är baserad på hur jämna de två toppchanserna är:
    /// - Liten skillnad (t.ex. 35% vs 33%) → hög poäng → bra att gardera
    /// - Stor skillnad (t.ex. 65% vs 20%) → låg poäng → säkert val, gardera ej
    /// Confidence från Claude påverkar rangordningen (low/medium får bonus).
    /// </summary>
    private static double ComputeGarderingScore(MatchAnalysis a)
    {
        var probs = new[] { a.StatisticalProbability.Home, a.StatisticalProbability.Draw, a.StatisticalProbability.Away };
        Array.Sort(probs);
        Array.Reverse(probs);

        // Basen: inversen av skillnaden mellan topp-2 (0 = lika sannolika, 1 = helt klart)
        double uncertaintyScore = 1.0 - (probs[0] - probs[1]);

        // Confidence-bonus: osäkra analyser är bättre garderingskandidater
        double confidenceBonus = a.Confidence switch
        {
            "low" => 0.15,
            "medium" => 0.05,
            _ => 0.0
        };

        return uncertaintyScore + confidenceBonus;
    }

    /// <summary>
    /// Beräknar Kelly-kriteriet för rekommenderat utfall.
    ///
    /// p = vår statistiska sannolikhet för rekommenderat utfall
    /// b = nettoodds baserat på publikens implicita odds (1/publicDist - 1)
    ///
    /// Negativt Kelly-värde = ingen edge → gardera inte
    /// </summary>
    private static double ComputeKelly(MatchAnalysis a)
    {
        // Plocka ut p och publik andel för rekommenderat utfall
        var (p, publicShare) = a.Recommendation switch
        {
            "1" => (a.StatisticalProbability.Home, a.PublicDistribution.Home),
            "X" => (a.StatisticalProbability.Draw, a.PublicDistribution.Draw),
            "2" => (a.StatisticalProbability.Away, a.PublicDistribution.Away),
            _ => (0.0, 0.33)
        };

        if (publicShare <= 0.01) return 0; // Undvik division med noll

        // b = nettoodds (om publiken spelar 30% → implicit odds = 1/0.3 ≈ 3.33 → nettovinst b = 2.33)
        var b = (1.0 / publicShare) - 1.0;

        // Kelly = (p * b - (1 - p)) / b
        var kelly = (p * b - (1 - p)) / b;
        return kelly;
    }

    /// <summary>
    /// Returnerar de två mest sannolika utfallen som strängar.
    /// </summary>
    private static List<string> GetTopTwoOutcomes(MatchAnalysis a)
    {
        var outcomes = new[]
        {
            ("1", a.StatisticalProbability.Home),
            ("X", a.StatisticalProbability.Draw),
            ("2", a.StatisticalProbability.Away)
        };

        return outcomes
            .OrderByDescending(o => o.Item2)
            .Take(2)
            .Select(o => o.Item1)
            .OrderBy(o => o)  // Sortera: 1, X, 2
            .ToList();
    }

    private static string BuildSummary(List<MatchSelection> selections, int totalRows, int helCount, int doubleCount)
    {
        var parts = new List<string>();
        if (helCount > 0)
            parts.Add($"{helCount} helgardering{(helCount > 1 ? "ar" : "")} (1/X/2)");
        if (doubleCount > 0)
            parts.Add($"{doubleCount} dubbelgardering{(doubleCount > 1 ? "ar" : "")}");

        int singles = selections.Count - helCount - doubleCount;
        if (singles > 0)
            parts.Add($"{singles} enkelt val");

        return $"System med {totalRows} rader: {string.Join(", ", parts)}.";
    }
}
