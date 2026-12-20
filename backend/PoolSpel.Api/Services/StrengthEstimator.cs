using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>En avslutad match ur ett lags perspektiv.</summary>
public record RecentMatch(DateTime Date, bool IsHome, int GoalsFor, int GoalsAgainst, double? XgFor, double? XgAgainst);

/// <summary>Tabellrad uppdelad på arena.</summary>
public record VenueRecord(int Played, int GoalsFor, int GoalsAgainst);

public record TeamStanding(int Rank, VenueRecord Home, VenueRecord Away);

/// <summary>Ligatabell med ligasnitt för hemma- och bortamål per match.</summary>
public record LeagueTable(Dictionary<int, TeamStanding> Teams, double HomeGoalsAvg, double AwayGoalsAvg);

/// <summary>
/// Skattar arena-specifika målförväntningar per lag genom att väga ihop tre källor:
///
///   1. Prior      – ligans snitt (vikt K matcher). Drar små urval mot mitten.
///   2. Säsong     – lagets hemma- resp. bortasplit i tabellen (vikt = antal spelade).
///   3. Senaste    – de senaste matcherna med xG om det finns (vikt 1.5) annars mål (vikt 1.0),
///                   tidsviktade med halveringstid HalfLifeDays och omräknade till rätt arena.
///
///   skattning = (K·prior + n_säsong·säsong + Σ wᵢ·vᵢ) / (K + n_säsong + Σ wᵢ)
///
/// Bayesiansk krympning: med 5 matcher xG är bruset stort, så priorn gör mycket nytta.
/// </summary>
/// <summary>Inställningar för StrengthEstimator (justerbara för backtest).</summary>
public sealed record StrengthOptions(
    double PriorWeight = 4.0,
    double XgWeight = 1.5,
    double GoalsWeight = 1.0,
    double HalfLifeDays = 120.0,
    int MaxSeasonGames = 19)
{
    public static readonly StrengthOptions Default = new();
}

public static class StrengthEstimator
{
    public const double DefaultLeagueHomeGoals = 1.50;
    public const double DefaultLeagueAwayGoals = 1.20;

    public static TeamStrengthInput? Estimate(
        IReadOnlyList<RecentMatch> homeRecent, TeamStanding? homeStanding,
        IReadOnlyList<RecentMatch> awayRecent, TeamStanding? awayStanding,
        double? leagueHomeGoals, double? leagueAwayGoals,
        DateTime asOf, StrengthOptions? options = null)
    {
        var o = options ?? StrengthOptions.Default;
        double h = leagueHomeGoals is > 0.3 and < 4 ? leagueHomeGoals.Value : DefaultLeagueHomeGoals;
        double a = leagueAwayGoals is > 0.3 and < 4 ? leagueAwayGoals.Value : DefaultLeagueAwayGoals;

        bool homeHasData = homeRecent.Count > 0 || homeStanding?.Home.Played > 0;
        bool awayHasData = awayRecent.Count > 0 || awayStanding?.Away.Played > 0;
        if (!homeHasData || !awayHasData) return null;

        var sources = new HashSet<string>();
        var homeScored = Rate(homeRecent, homeStanding?.Home, contextHome: true, scored: true, h, a, asOf, sources, o);
        var homeConceded = Rate(homeRecent, homeStanding?.Home, contextHome: true, scored: false, h, a, asOf, sources, o);
        var awayScored = Rate(awayRecent, awayStanding?.Away, contextHome: false, scored: true, h, a, asOf, sources, o);
        var awayConceded = Rate(awayRecent, awayStanding?.Away, contextHome: false, scored: false, h, a, asOf, sources, o);

        double sample = (homeScored.Sample + awayScored.Sample) / 2;

        return new TeamStrengthInput(
            HomeScored: Math.Round(homeScored.Value, 3),
            HomeConceded: Math.Round(homeConceded.Value, 3),
            AwayScored: Math.Round(awayScored.Value, 3),
            AwayConceded: Math.Round(awayConceded.Value, 3),
            LeagueHomeGoals: Math.Round(h, 3),
            LeagueAwayGoals: Math.Round(a, 3),
            DataSource: sources.Count == 0 ? "prior" : string.Join("+", sources.OrderBy(s => s)),
            SampleSize: Math.Round(sample, 1));
    }

    /// <param name="contextHome">true = skatta för hemmamatch, false = bortamatch</param>
    /// <param name="scored">true = gjorda mål, false = insläppta mål</param>
    private static (double Value, double Sample) Rate(
        IReadOnlyList<RecentMatch> recent, VenueRecord? season,
        bool contextHome, bool scored, double h, double a, DateTime asOf, HashSet<string> sources, StrengthOptions o)
    {
        // Förväntat värde för statistiken i en given arena enligt ligasnittet
        double Baseline(bool atHome) => (atHome, scored) switch
        {
            (true, true) => h,    // gjorda hemma
            (true, false) => a,   // insläppta hemma = motståndarens bortamål
            (false, true) => a,   // gjorda borta
            (false, false) => h,  // insläppta borta = motståndarens hemmamål
        };

        double prior = Baseline(contextHome);
        double num = o.PriorWeight * prior;
        double den = o.PriorWeight;
        double sample = 0;

        if (season is { Played: > 0 })
        {
            int n = Math.Min(season.Played, o.MaxSeasonGames);
            double rate = (scored ? season.GoalsFor : season.GoalsAgainst) / (double)season.Played;
            num += n * rate;
            den += n;
            sample += n;
            sources.Add("season");
        }

        foreach (var m in recent)
        {
            double? xg = scored ? m.XgFor : m.XgAgainst;
            double value = xg ?? (scored ? m.GoalsFor : m.GoalsAgainst);
            double typeWeight = xg.HasValue ? o.XgWeight : o.GoalsWeight;
            sources.Add(xg.HasValue ? "xg" : "goals");

            // Räkna om till rätt arena: en bortamatch säger något om hemmastyrkan, men skalad
            double venueFactor = Baseline(contextHome) / Baseline(m.IsHome);

            double days = Math.Max(0, (asOf - m.Date).TotalDays);
            double decay = Math.Pow(0.5, days / o.HalfLifeDays);

            double w = typeWeight * decay;
            num += w * value * venueFactor;
            den += w;
            sample += decay;
        }

        return (num / den, sample);
    }
}
