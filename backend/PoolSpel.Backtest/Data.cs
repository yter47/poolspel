using System.Globalization;
using PoolSpel.Api.Services;

namespace PoolSpel.Backtest;

/// <summary>Marknadens sannolikheter (marginal borttagen) för en match.</summary>
public sealed record MatchOdds(double[]? Opening, double[]? Closing, double[]? OverOpening, double[]? OverClosing);

public sealed record Outcome(string Season, string League, FdMatch Match, MatchOdds Odds)
{
    public int Result => Match.HomeGoals > Match.AwayGoals ? 0 : Match.HomeGoals == Match.AwayGoals ? 1 : 2;
    public int Over => Match.HomeGoals + Match.AwayGoals > 2.5 ? 0 : 1;
}

public static class Data
{
    private const string BaseUrl = "https://www.football-data.co.uk/mmz4281/";

    /// <summary>Laddar ner det som saknas. Innevarande säsong hämtas om efter ett dygn.</summary>
    public static async Task<Dictionary<(string Season, string League), string>> DownloadAsync(
        string dir, IEnumerable<string> seasons, IEnumerable<string> leagues)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PoolSpel-backtest/1.0");
        var current = FootballDataService.SeasonCode(FootballDataService.SeasonStartYear(DateTime.Today));
        var result = new Dictionary<(string, string), string>();

        foreach (var season in seasons)
        foreach (var league in leagues)
        {
            var path = Path.Combine(dir, $"{season}_{league}.csv");
            bool stale = !File.Exists(path) ||
                         (season == current && File.GetLastWriteTime(path) < DateTime.Now.AddDays(-1));
            if (stale)
            {
                try
                {
                    var text = await http.GetStringAsync($"{BaseUrl}{season}/{league}.csv");
                    if (text.StartsWith("Div", StringComparison.Ordinal) || text.StartsWith("\uFEFFDiv", StringComparison.Ordinal))
                        await File.WriteAllTextAsync(path, text);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"  kunde inte hämta {season}/{league}: {e.Message}");
                }
            }
            if (File.Exists(path)) result[(season, league)] = await File.ReadAllTextAsync(path);
        }
        return result;
    }

    /// <summary>
    /// Odds per match. Stängning: Betfair-börsen (låg marginal), annars bookmakersnittet.
    /// Öppning: bookmakersnittet när filen skapades (ungefär när Oddset och Svenska Spel öppnar).
    /// </summary>
    public static Dictionary<(string, DateTime, string), MatchOdds> ReadOdds(string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var h = lines[0].TrimStart('\uFEFF').Trim().Split(',');
        int Col(string n) => Array.IndexOf(h, n);
        int cDate = Col("Date"), cHome = Col("HomeTeam"), cAway = Col("AwayTeam");
        var res = new Dictionary<(string, DateTime, string), MatchOdds>();

        foreach (var line in lines.Skip(1))
        {
            var f = line.Trim().Split(',');
            if (f.Length <= Math.Max(cHome, cAway)) continue;
            double D(string n)
            {
                int i = Col(n);
                return i >= 0 && i < f.Length &&
                       double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            }
            double[]? Probs(params string[] cols)
            {
                var o = cols.Select(D).ToArray();
                return o.All(x => x > 1) ? GoalModel.Devig(o) : null;
            }
            if (!DateTime.TryParseExact(f[cDate], ["dd/MM/yyyy", "dd/MM/yy"], CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) continue;

            var closing = Probs("BFECH", "BFECD", "BFECA") ?? Probs("AvgCH", "AvgCD", "AvgCA");
            var opening = Probs("AvgH", "AvgD", "AvgA");
            var overC = Probs("BFEC>2.5", "BFEC<2.5") ?? Probs("AvgC>2.5", "AvgC<2.5");
            var overO = Probs("Avg>2.5", "Avg<2.5");
            res[(f[cHome], date, f[cAway])] = new MatchOdds(opening, closing, overO, overC);
        }
        return res;
    }
}
