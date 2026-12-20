using System.Text;
using PoolSpel.Api.Services;

namespace PoolSpel.Backtest;

/// <summary>
/// Jämför modellerna mot marknaden. Måttet är log loss (snittet av −ln p för det som hände; lägre = bättre).
///
///   Ensam    – modellen utan marknaden.
///   Vinst    – hur mycket log loss sjunker när modellen vägs in i marknaden med bästa vikten
///              (i tusendelar; positivt = modellen tillför något marknaden saknar).
///   ±        – ungefärligt medelfel för vinsten vid 10 % vikt. Vinster under ungefär 2× medelfelet kan vara slump.
/// </summary>
public static class Report
{
    private static readonly double[] Weights = [0, 0.01, 0.02, 0.03, 0.04, 0.05, 0.10, 0.15, 0.20, 0.30, 0.40, 0.50];

    public static string Build(List<Outcome> outcomes, Dictionary<string, List<Prediction>> results, List<string> names)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Backtest {DateTime.Now:yyyy-MM-dd HH:mm} – {outcomes.Count} matcher");
        sb.AppendLine(string.Join(", ", outcomes.GroupBy(o => o.Season).Select(g => $"{g.Key}: {g.Count()}")));
        sb.AppendLine("Log loss: lägre = bättre. Vinst = minskning i tusendelar när modellen vägs in i marknaden (bästa vikt).");
        sb.AppendLine();

        Section(sb, "1X2 mot STÄNGNINGSODDS (svårast att slå)", outcomes, results, names,
            o => o.Odds.Closing, o => o.Result, p => p.OneXTwo);
        Section(sb, "1X2 mot ÖPPNINGSODDS (närmare när du spelar)", outcomes, results, names,
            o => o.Odds.Opening, o => o.Result, p => p.OneXTwo);
        Section(sb, "Över/under 2,5 mot STÄNGNINGSODDS", outcomes, results, names,
            o => o.Odds.OverClosing, o => o.Over, p => p.Over25);
        Section(sb, "Över/under 2,5 mot ÖPPNINGSODDS", outcomes, results, names,
            o => o.Odds.OverOpening, o => o.Over, p => p.Over25);

        foreach (var season in outcomes.Select(o => o.Season).Distinct())
        {
            var idx = outcomes.Select((o, i) => (o, i)).Where(x => x.o.Season == season).Select(x => x.i).ToList();
            var sub = idx.Select(i => outcomes[i]).ToList();
            var subRes = results.ToDictionary(kv => kv.Key, kv => idx.Select(i => kv.Value[i]).ToList());
            Section(sb, $"1X2 mot öppningsodds, bara säsong {season}", sub, subRes, names,
                o => o.Odds.Opening, o => o.Result, p => p.OneXTwo);
        }
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, string title, List<Outcome> outcomes,
        Dictionary<string, List<Prediction>> results, List<string> names,
        Func<Outcome, double[]?> market, Func<Outcome, int> actual, Func<Prediction, double[]> model)
    {
        var idx = Enumerable.Range(0, outcomes.Count).Where(i => market(outcomes[i]) is not null).ToList();
        if (idx.Count == 0) return;
        double marketLl = idx.Average(i => -Math.Log(market(outcomes[i])![actual(outcomes[i])]));

        sb.AppendLine($"== {title} – {idx.Count} matcher, marknaden {marketLl:F4}");
        sb.AppendLine($"{"Modell",-38} {"Ensam",7} {"Bästa vikt",10} {"Vinst",7} {"Vid 10 %",9} {"±",5}");

        var rows = new List<(string Name, double Alone, double W, double Gain, double Gain10, double Se)>();
        foreach (var name in names)
        {
            var preds = results[name];
            double alone = idx.Average(i => -Math.Log(Math.Max(model(preds[i])[actual(outcomes[i])], 1e-9)));
            double LossAt(double w, int i)
            {
                var mk = market(outcomes[i])!;
                var p = w == 0 ? mk : GoalModel.LogPool(mk, 1 - w, model(preds[i]), w);
                return -Math.Log(p[actual(outcomes[i])]);
            }
            var byWeight = Weights.Select(w => (W: w, Ll: idx.Average(i => LossAt(w, i)))).ToList();
            var best = byWeight.MinBy(x => x.Ll);

            // Parvis skillnad vid 10 % för ett ungefärligt medelfel
            var diffs = idx.Select(i => LossAt(0, i) - LossAt(0.10, i)).ToArray();
            double mean = diffs.Average();
            double sd = Math.Sqrt(diffs.Sum(d => (d - mean) * (d - mean)) / (diffs.Length - 1));
            rows.Add((name, alone, best.W, (marketLl - best.Ll) * 1000, mean * 1000, sd / Math.Sqrt(diffs.Length) * 1000));
        }
        foreach (var r in rows.OrderByDescending(r => r.Gain).ThenBy(r => r.Alone))
            sb.AppendLine($"{Trim(r.Name, 38),-38} {r.Alone,7:F4} {r.W,10:P0} {r.Gain,7:F2} {r.Gain10,9:F2} {r.Se,5:F2}");
        sb.AppendLine();
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
