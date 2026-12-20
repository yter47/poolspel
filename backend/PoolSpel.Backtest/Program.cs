// Backtest av målmodellen mot marknadens odds.
//
// Kör:  dotnet run --project backend/PoolSpel.Backtest -c Release
//
// Hämtar matcher och odds från football-data.co.uk (cachas i data/), räknar varje match med bara
// data som fanns före matchdagen och jämför modellerna mot marknaden med log loss (lägre = bättre).
// Det som räknas är om modellen förbättrar marknadens sannolikheter när den vägs in – inte hur bra
// modellen är ensam.

using System.Globalization;
using System.Text;
using PoolSpel.Api.Services;
using PoolSpel.Backtest;

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = new CultureInfo("sv-SE");

var dataDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "data");
Directory.CreateDirectory(dataDir);
var filter = args.SkipWhile(a => a != "--only").Skip(1).FirstOrDefault();

string[] seasons = ["2425", "2526", "2627"];
string[] testSeasons = ["2526", "2627"];
var leagueCodes = FootballDataService.MainLeagues.Keys.ToArray();

Console.WriteLine("Hämtar data…");
var files = await Data.DownloadAsync(dataDir, seasons, leagueCodes);

var predictors = Predictors.All()
    .Where(p => filter is null || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name == Predictors.BaselineName)
    .ToList();

var results = predictors.ToDictionary(p => p.Name, _ => new List<Prediction>());
var outcomes = new List<Outcome>();

foreach (var season in testSeasons)
{
    var prev = seasons[Array.IndexOf(seasons, season) - 1];
    var leagues = new List<FootballDataService.LeagueData>();
    var odds = new Dictionary<(string, DateTime, string), MatchOdds>();
    foreach (var code in leagueCodes)
    {
        if (!files.TryGetValue((season, code), out var cur)) continue;
        var current = FootballDataService.Parse(cur, code, season);
        var previous = files.TryGetValue((prev, code), out var p) ? FootballDataService.Parse(p, code, prev) : [];
        leagues.Add(new(code, code, FootballDataService.GroupOf(code), current, previous));
        foreach (var kv in Data.ReadOdds(cur)) odds[kv.Key] = kv.Value;
    }
    var ctx = new Context(FootballDataService.Db.Create(leagues), leagues);

    int before = outcomes.Count;
    foreach (var league in leagues)
    foreach (var m in league.Current.OrderBy(m => m.Date))
    {
        if (!odds.TryGetValue((m.Home, m.Date, m.Away), out var od) || od.Closing is null) continue;
        var preds = new Dictionary<string, (double L, double M)>();
        foreach (var p in predictors)
            if (p.Predict(ctx, league, m) is { } lm) preds[p.Name] = lm;
        if (preds.Count != predictors.Count) continue;   // samma matcher för alla modeller

        outcomes.Add(new Outcome(season, league.Code, m, od));
        foreach (var (name, lm) in preds) results[name].Add(Prediction.From(lm.L, lm.M));
    }
    Console.WriteLine($"  {season}: {outcomes.Count - before} matcher med odds och modellvärden");
}

var report = Report.Build(outcomes, results, predictors.Select(p => p.Name).ToList());
Console.WriteLine();
Console.WriteLine(report);
var file = Path.Combine(dataDir, $"resultat-{DateTime.Now:yyyy-MM-dd-HHmm}.txt");
File.WriteAllText(file, report);
Console.WriteLine($"Sparat: {Path.GetFullPath(file)}");
