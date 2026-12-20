using System.Globalization;
using Microsoft.Extensions.Caching.Memory;
using PoolSpel.Api.HttpClients;
using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>En spelad match ur football-data.co.uks CSV-filer.</summary>
public record FdMatch(
    string League, string Season, DateTime Date, string Home, string Away, int HomeGoals, int AwayGoals,
    double? HomeXg = null, double? AwayXg = null,
    int? HomeSot = null, int? AwaySot = null,
    int? HomeCorners = null, int? AwayCorners = null,
    int? HomeCards = null, int? AwayCards = null);

/// <summary>
/// Statistik från football-data.co.uk – gratis, utan nyckel och utan anropsgräns.
///
/// Alla matcher i säsongen laddas ner som CSV (en fil per liga) och cachas. Ur dem räknas:
///   - Form (alla arenor + hemma/borta) och inbördes möten
///   - Senaste matcherna med xG → TeamStrengthInput till Dixon-Coles (samma som API-Football gav)
///   - Tabell med hemma-/bortasplit, räknad ur resultaten
///   - Förväntade hörnor, kort och skott på mål (MatchCounts) för Oddset
///
/// Saknas: skador och laguppställningar. Filerna uppdateras ungefär två gånger i veckan.
/// </summary>
public class FootballDataService : IFootballStatsService
{
    public const string SourceName = "football-data.co.uk";

    /// <summary>Huvudligor (en fil per säsong, med xG, skott, hörnor och kort).</summary>
    public static readonly IReadOnlyDictionary<string, string> MainLeagues = new Dictionary<string, string>
    {
        ["E0"] = "Premier League", ["E1"] = "Championship", ["E2"] = "League One", ["E3"] = "League Two",
        ["EC"] = "National League",
        ["SC0"] = "Premiership", ["SC1"] = "Scottish Championship", ["SC2"] = "Scottish League One",
        ["SC3"] = "Scottish League Two",
        ["D1"] = "Bundesliga", ["D2"] = "2. Bundesliga", ["I1"] = "Serie A", ["I2"] = "Serie B",
        ["SP1"] = "La Liga", ["SP2"] = "Segunda División", ["F1"] = "Ligue 1", ["F2"] = "Ligue 2",
        ["N1"] = "Eredivisie", ["B1"] = "Jupiler Pro League", ["P1"] = "Primeira Liga",
        ["T1"] = "Süper Lig", ["G1"] = "Super League Greece",
    };

    /// <summary>Övriga ligor (alla säsonger i en fil, bara resultat).</summary>
    public static readonly IReadOnlyDictionary<string, string> ExtraLeagues = new Dictionary<string, string>
    {
        ["SWE"] = "Allsvenskan", ["NOR"] = "Eliteserien", ["DNK"] = "Superligaen", ["FIN"] = "Veikkausliiga",
        ["AUT"] = "Österrikiska Bundesliga", ["SWZ"] = "Schweiziska Super League", ["POL"] = "Ekstraklasa",
        ["IRL"] = "League of Ireland", ["ROU"] = "Liga I", ["USA"] = "MLS", ["MEX"] = "Liga MX",
        ["BRA"] = "Brasiliens Serie A", ["ARG"] = "Liga Profesional", ["JPN"] = "J1 League",
    };

    private const int RecentCount = 10;
    private const int FormLength = 5;
    private const int H2HCount = 5;
    private const int CountMatches = 20;
    private const double CountPriorWeight = 5.0;
    private const double HalfLifeDays = 120.0;
    private const double MinTeamScore = 0.5;
    private const double MinCupTeamScore = 0.6;

    private static readonly TimeSpan CurrentFileCache = TimeSpan.FromHours(6);
    private static readonly TimeSpan PreviousFileCache = TimeSpan.FromDays(7);
    private static readonly TimeSpan DbCache = TimeSpan.FromHours(1);
    private static readonly TimeSpan StatsCache = TimeSpan.FromMinutes(60);
    private static readonly SemaphoreSlim LoadLock = new(1, 1);
    private static readonly SemaphoreSlim DownloadThrottle = new(6);

    private readonly FootballDataClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<FootballDataService> _logger;

    public FootballDataService(FootballDataClient client, IMemoryCache cache, ILogger<FootballDataService> logger)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
    }

    // ---------------------------------------------------------------------------
    // Publikt
    // ---------------------------------------------------------------------------

    public async Task<MatchStats?> GetMatchStatsAsync(string homeTeam, string awayTeam, DateTime matchDate)
    {
        var key = $"fd_stats_{homeTeam}_{awayTeam}_{matchDate:yyyyMMdd}";
        if (_cache.TryGetValue(key, out MatchStats? cached) && cached is not null) return cached;

        var db = await GetDbAsync(matchDate);
        var stats = Build(db, homeTeam, awayTeam, matchDate);
        if (stats is null)
        {
            _logger.LogWarning("football-data.co.uk: hittade inte {Home} – {Away}", homeTeam, awayTeam);
            return null;
        }

        _cache.Set(key, stats, StatsCache);
        return stats;
    }

    // ---------------------------------------------------------------------------
    // Databas (alla nedladdade matcher)
    // ---------------------------------------------------------------------------

    public sealed record LeagueData(string Code, string Name, string Group, List<FdMatch> Current, List<FdMatch> Previous)
    {
        public HashSet<string> Teams { get; } =
            (Current.Count > 0 ? Current : Previous).SelectMany(m => new[] { m.Home, m.Away }).ToHashSet();
    }

    public sealed record Averages(
        int Matches, double HomeGoals, double AwayGoals,
        double? HomeCorners, double? AwayCorners, double? HomeCards, double? AwayCards,
        double? HomeSot, double? AwaySot);

    public sealed class Db
    {
        public List<LeagueData> Leagues { get; } = [];
        public Dictionary<string, List<FdMatch>> ByTeam { get; } = [];   // "grupp|lag" → matcher, nyast först
        public Dictionary<string, Averages> AveragesBySeason { get; } = []; // "liga|säsong"
        public Dictionary<string, string> GroupOfLeague { get; } = [];

        public static string TeamKey(string group, string team) => $"{group}|{team}";

        public static Db Create(IEnumerable<LeagueData> leagues)
        {
            var db = new Db();
            foreach (var l in leagues.Where(l => l.Current.Count + l.Previous.Count > 0))
            {
                db.Leagues.Add(l);
                db.GroupOfLeague[l.Code] = l.Group;
                foreach (var season in l.Current.Concat(l.Previous).GroupBy(m => m.Season))
                {
                    if (ComputeAverages(season.ToList()) is { } avg)
                        db.AveragesBySeason[$"{l.Code}|{season.Key}"] = avg;
                }
                foreach (var m in l.Current.Concat(l.Previous))
                {
                    foreach (var team in new[] { m.Home, m.Away })
                    {
                        var k = TeamKey(l.Group, team);
                        if (!db.ByTeam.TryGetValue(k, out var list)) db.ByTeam[k] = list = [];
                        list.Add(m);
                    }
                }
            }
            foreach (var list in db.ByTeam.Values) list.Sort((a, b) => b.Date.CompareTo(a.Date));
            return db;
        }
    }

    private async Task<Db> GetDbAsync(DateTime matchDate)
    {
        var season = SeasonStartYear(matchDate);
        var key = $"fd_db_{season}";
        if (_cache.TryGetValue(key, out Db? db) && db is not null) return db;

        await LoadLock.WaitAsync();
        try
        {
            if (_cache.TryGetValue(key, out db) && db is not null) return db;

            var current = SeasonCode(season);
            var previous = SeasonCode(season - 1);

            var mainTasks = MainLeagues.Select(async kv =>
            {
                var cur = await GetFileAsync($"mmz4281/{current}/{kv.Key}.csv", kv.Key, current, CurrentFileCache);
                var prev = await GetFileAsync($"mmz4281/{previous}/{kv.Key}.csv", kv.Key, previous, PreviousFileCache);
                return new LeagueData(kv.Key, kv.Value, GroupOf(kv.Key), cur, prev);
            });
            var extraTasks = ExtraLeagues.Select(async kv =>
            {
                var code = kv.Key;
                var all = await GetFileAsync($"new/{code}.csv", code, null, CurrentFileCache);
                var seasons = all.GroupBy(m => m.Season)
                    .OrderByDescending(g => g.Max(m => m.Date))
                    .Select(g => g.ToList()).ToList();
                return new LeagueData(code, kv.Value, code,
                    seasons.ElementAtOrDefault(0) ?? [], seasons.ElementAtOrDefault(1) ?? []);
            });

            var leagues = await Task.WhenAll(mainTasks.Concat(extraTasks));
            db = Db.Create(leagues);

            int matches = db.Leagues.Sum(l => l.Current.Count);
            _logger.LogInformation("football-data.co.uk: {Leagues} ligor, {Matches} matcher denna säsong",
                db.Leagues.Count, matches);

            // Misslyckad nedladdning: försök igen snart i stället för om en timme
            _cache.Set(key, db, matches > 0 ? DbCache : TimeSpan.FromMinutes(2));
            return db;
        }
        finally
        {
            LoadLock.Release();
        }
    }

    private async Task<List<FdMatch>> GetFileAsync(string path, string league, string? season, TimeSpan ttl)
    {
        var key = $"fd_file_{path}";
        if (_cache.TryGetValue(key, out List<FdMatch>? cached) && cached is not null) return cached;

        await DownloadThrottle.WaitAsync();
        try
        {
            var csv = await _client.GetCsvAsync(path);
            if (csv is null) return [];
            var matches = Parse(csv, league, season);
            _cache.Set(key, matches, ttl);
            return matches;
        }
        finally
        {
            DownloadThrottle.Release();
        }
    }

    /// <summary>Säsongens startår: juli–december → samma år, annars föregående.</summary>
    public static int SeasonStartYear(DateTime date) => date.Month >= 7 ? date.Year : date.Year - 1;

    /// <summary>2026 → "2627".</summary>
    public static string SeasonCode(int startYear) => $"{startYear % 100:00}{(startYear + 1) % 100:00}";

    /// <summary>Ligor i samma land delar lag (upp- och nedflyttning): E0/E1/EC → "E", SC0 → "SC".</summary>
    public static string GroupOf(string code) => code == "EC" ? "E" : code.TrimEnd('0', '1', '2', '3', '4');

    // ---------------------------------------------------------------------------
    // CSV
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Läser en football-data-fil. Huvudligor har kolumnerna HomeTeam/AwayTeam/FTHG/FTAG (+ HxG, HST,
    /// HC, HY, HR …), övriga filer Home/Away/HG/AG och en Season-kolumn.
    /// </summary>
    public static List<FdMatch> Parse(string csv, string league, string? season)
    {
        var lines = csv.TrimStart('\uFEFF').Split('\n');
        if (lines.Length < 2) return [];
        var header = SplitCsv(lines[0]);
        var idx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < header.Count; i++)
            if (header[i].Length > 0) idx.TryAdd(header[i], i);

        int Col(params string[] names) => names.Select(n => idx.GetValueOrDefault(n, -1)).FirstOrDefault(i => i >= 0, -1);
        int cDate = Col("Date"), cHome = Col("HomeTeam", "Home"), cAway = Col("AwayTeam", "Away");
        int cHg = Col("FTHG", "HG"), cAg = Col("FTAG", "AG"), cSeason = Col("Season");
        int cHxg = Col("HxG"), cAxg = Col("AxG"), cHst = Col("HST"), cAst = Col("AST");
        int cHc = Col("HC"), cAc = Col("AC"), cHy = Col("HY"), cAy = Col("AY"), cHr = Col("HR"), cAr = Col("AR");
        if (cDate < 0 || cHome < 0 || cAway < 0 || cHg < 0 || cAg < 0) return [];

        var result = new List<FdMatch>();
        foreach (var raw in lines.Skip(1))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var f = SplitCsv(line);
            string Get(int i) => i >= 0 && i < f.Count ? f[i].Trim() : "";
            int? Int(int i) => int.TryParse(Get(i), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
            double? Dbl(int i) => double.TryParse(Get(i), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

            if (!TryParseDate(Get(cDate), out var date)) continue;
            var home = Get(cHome);
            var away = Get(cAway);
            if (home.Length == 0 || away.Length == 0 || Int(cHg) is not int hg || Int(cAg) is not int ag) continue;

            int? Cards(int yellow, int red) => Int(yellow) is int y ? y + (Int(red) ?? 0) : null;
            var seasonValue = season ?? (cSeason >= 0 ? Get(cSeason) : "");

            result.Add(new FdMatch(
                league, seasonValue, date, home, away, hg, ag,
                Dbl(cHxg), Dbl(cAxg), Int(cHst), Int(cAst), Int(cHc), Int(cAc), Cards(cHy, cHr), Cards(cAy, cAr)));
        }
        return result;
    }

    private static bool TryParseDate(string s, out DateTime date) =>
        DateTime.TryParseExact(s, ["dd/MM/yyyy", "dd/MM/yy", "d/M/yyyy", "d/M/yy"], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date);

    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (var c in line)
        {
            if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted) { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }

    public static Averages? ComputeAverages(List<FdMatch> matches)
    {
        if (matches.Count < 10) return null;
        static (double?, double?) Avg(List<FdMatch> ms, Func<FdMatch, int?> h, Func<FdMatch, int?> a)
        {
            var with = ms.Where(m => h(m).HasValue && a(m).HasValue).ToList();
            return with.Count < 20 ? (null, null) : (with.Average(m => h(m)!.Value), with.Average(m => a(m)!.Value));
        }
        var (hc, ac) = Avg(matches, m => m.HomeCorners, m => m.AwayCorners);
        var (hy, ay) = Avg(matches, m => m.HomeCards, m => m.AwayCards);
        var (hs, @as) = Avg(matches, m => m.HomeSot, m => m.AwaySot);
        return new Averages(matches.Count, matches.Average(m => m.HomeGoals), matches.Average(m => m.AwayGoals),
            hc, ac, hy, ay, hs, @as);
    }

    // ---------------------------------------------------------------------------
    // Lagmatchning
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Hittar ligan där båda lagen finns (bäst sammanlagd namnlikhet). Cupmatcher mellan
    /// lag i olika ligor faller tillbaka på bästa träff per lag.
    /// </summary>
    public static (LeagueData HomeLeague, string Home, LeagueData AwayLeague, string Away)? Resolve(
        Db db, string homeTeam, string awayTeam)
    {
        (string Name, double Score) Best(LeagueData l, string query) =>
            l.Teams.Select(t => (t, TeamMatcher.Score(query, t))).DefaultIfEmpty(("", 0)).MaxBy(x => x.Item2);

        var sameLeague = db.Leagues
            .Select(l => (League: l, H: Best(l, homeTeam), A: Best(l, awayTeam)))
            .Where(x => x.H.Score >= MinTeamScore && x.A.Score >= MinTeamScore && x.H.Name != x.A.Name)
            .OrderByDescending(x => x.H.Score + x.A.Score)
            .FirstOrDefault();
        if (sameLeague.League is not null)
            return (sameLeague.League, sameLeague.H.Name, sameLeague.League, sameLeague.A.Name);

        if (db.Leagues.Count == 0) return null;
        var home = db.Leagues.Select(l => (League: l, Best: Best(l, homeTeam))).MaxBy(x => x.Best.Score);
        var away = db.Leagues.Select(l => (League: l, Best: Best(l, awayTeam))).MaxBy(x => x.Best.Score);
        if (home.League is null || away.League is null ||
            home.Best.Score < MinCupTeamScore || away.Best.Score < MinCupTeamScore)
            return null;
        return (home.League, home.Best.Name, away.League, away.Best.Name);
    }

    // ---------------------------------------------------------------------------
    // Statistik för en match
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Inställningar för målmodellen. Valda med backtestet (backend/PoolSpel.Backtest) över ~10 800 matcher:
    /// motståndarjusterade styrkor per liga slog lagsnitten tydligt (log loss 1X2 1,020 mot 1,041).
    /// </summary>
    public static readonly RatingOptions GoalRatings = new(HalfLifeDays: 180, PriorMatches: 5, XgShare: 0.5);

    /// <param name="useRatings">false = de äldre lagsnitten (StrengthEstimator), för jämförelse i backtest.</param>
    public static MatchStats? Build(Db db, string homeTeam, string awayTeam, DateTime matchDate,
        StrengthOptions? options = null, bool useRatings = true)
    {
        if (Resolve(db, homeTeam, awayTeam) is not { } r) return null;

        var cutoff = matchDate.Date;
        List<FdMatch> History(LeagueData l, string team) =>
            db.ByTeam.GetValueOrDefault(Db.TeamKey(l.Group, team), []).Where(m => m.Date < cutoff).ToList();

        var homeHistory = History(r.HomeLeague, r.Home);
        var awayHistory = History(r.AwayLeague, r.Away);
        if (homeHistory.Count == 0 || awayHistory.Count == 0) return null;

        var homeRecent = homeHistory.Take(RecentCount).Select(m => ToRecent(m, r.Home)).ToList();
        var awayRecent = awayHistory.Take(RecentCount).Select(m => ToRecent(m, r.Away)).ToList();

        var homeStanding = Standing(r.HomeLeague, r.Home, cutoff, out _);
        var awayStanding = Standing(r.AwayLeague, r.Away, cutoff, out _);
        var avg = LeagueAverages(r.HomeLeague, cutoff);

        var strength = StrengthEstimator.Estimate(
            homeRecent, homeStanding, awayRecent, awayStanding, avg?.HomeGoals, avg?.AwayGoals, matchDate, options);
        // Lag i samma liga: motståndarjusterade styrkor. Cupmatcher mellan ligor behåller lagsnitten.
        if (useRatings && r.HomeLeague == r.AwayLeague &&
            RatingsStrength(r.HomeLeague, r.Home, r.Away, cutoff) is { } rated)
            strength = rated;

        var (homeXg, homeXgAgainst) = XgAverages(homeRecent);
        var (awayXg, awayXgAgainst) = XgAverages(awayRecent);

        var h2h = homeHistory
            .Where(m => (m.Home == r.Home && m.Away == r.Away) || (m.Home == r.Away && m.Away == r.Home))
            .Take(H2HCount)
            .Select(m => new H2HResult(m.Date, m.Home, m.Away, m.HomeGoals, m.AwayGoals))
            .ToList();

        return new MatchStats(
            HomeTeam: homeTeam,
            AwayTeam: awayTeam,
            HomeForm: Form(homeRecent),
            AwayForm: Form(awayRecent),
            HomeFormHome: Form(homeHistory.Select(m => ToRecent(m, r.Home)).Where(m => m.IsHome)),
            AwayFormAway: Form(awayHistory.Select(m => ToRecent(m, r.Away)).Where(m => !m.IsHome)),
            HeadToHead: h2h,
            HomeXgAvg: homeXg,
            AwayXgAvg: awayXg,
            HomeXgAgainst: homeXgAgainst,
            AwayXgAgainst: awayXgAgainst,
            HomeLeaguePosition: homeStanding?.Rank,
            AwayLeaguePosition: awayStanding?.Rank,
            HomeInjuries: null,
            AwayInjuries: null,
            Strength: strength,
            Counts: Counts(db, avg, homeHistory, r.Home, awayHistory, r.Away, matchDate),
            Source: SourceName,
            DataUntil: new[] { homeHistory[0].Date, awayHistory[0].Date }.Max());
    }

    private static RecentMatch ToRecent(FdMatch m, string team)
    {
        bool home = m.Home == team;
        return new RecentMatch(m.Date, home,
            home ? m.HomeGoals : m.AwayGoals, home ? m.AwayGoals : m.HomeGoals,
            home ? m.HomeXg : m.AwayXg, home ? m.AwayXg : m.HomeXg);
    }

    private static string Form(IEnumerable<RecentMatch> matches) => string.Concat(matches.Take(FormLength)
        .Select(m => m.GoalsFor > m.GoalsAgainst ? 'W' : m.GoalsFor == m.GoalsAgainst ? 'D' : 'L'));

    private static (double, double) XgAverages(List<RecentMatch> recent)
    {
        var with = recent.Where(m => m.XgFor.HasValue && m.XgAgainst.HasValue).Take(5).ToList();
        return with.Count == 0 ? (0, 0)
            : (Math.Round(with.Average(m => m.XgFor!.Value), 2), Math.Round(with.Average(m => m.XgAgainst!.Value), 2));
    }

    /// <summary>
    /// Målförväntningar ur <see cref="TeamRatings"/>, uttryckta som TeamStrengthInput så att
    /// PoissonService ger exakt λ = bas·hemma·anfall_h·försvar_b och μ = bas·anfall_b·försvar_h.
    /// </summary>
    private static TeamStrengthInput? RatingsStrength(LeagueData league, string home, string away, DateTime cutoff)
    {
        var fit = TeamRatings.Fit(league.Current.Concat(league.Previous), cutoff, GoalRatings);
        if (fit is null || !fit.Teams.TryGetValue(home, out var h) || !fit.Teams.TryGetValue(away, out var a))
            return null;
        double lh = fit.Base * fit.Home, la = fit.Base;
        bool xg = league.Current.Any(m => m.Date < cutoff && m.HomeXg.HasValue);
        return new TeamStrengthInput(
            HomeScored: Math.Round(lh * h.Attack, 3),
            HomeConceded: Math.Round(la * h.Defence, 3),
            AwayScored: Math.Round(la * a.Attack, 3),
            AwayConceded: Math.Round(lh * a.Defence, 3),
            LeagueHomeGoals: Math.Round(lh, 3),
            LeagueAwayGoals: Math.Round(la, 3),
            DataSource: xg ? "ratings+xg" : "ratings",
            SampleSize: Math.Round((h.Matches + a.Matches) / 2, 1));
    }

    /// <summary>Ligasnitt ur matcher före <paramref name="cutoff"/> (så att backtest inte ser framtiden).</summary>
    private static Averages? LeagueAverages(LeagueData league, DateTime cutoff)
    {
        var current = league.Current.Where(m => m.Date < cutoff).ToList();
        if (current.Count >= 30 && ComputeAverages(current) is { } a) return a;
        return ComputeAverages(current.Concat(league.Previous.Where(m => m.Date < cutoff)).ToList());
    }

    /// <summary>Tabellplacering och hemma-/bortasplit, räknad ur säsongens resultat före matchdagen.</summary>
    public static TeamStanding? Standing(LeagueData league, string team, DateTime cutoff, out int teams)
    {
        var played = league.Current.Where(m => m.Date < cutoff).ToList();
        var rows = new Dictionary<string, (int Pts, int Gf, int Ga, int Hp, int Hgf, int Hga, int Ap, int Agf, int Aga)>();
        foreach (var m in played)
        {
            var h = rows.GetValueOrDefault(m.Home);
            var a = rows.GetValueOrDefault(m.Away);
            int hp = m.HomeGoals > m.AwayGoals ? 3 : m.HomeGoals == m.AwayGoals ? 1 : 0;
            int ap = m.AwayGoals > m.HomeGoals ? 3 : m.HomeGoals == m.AwayGoals ? 1 : 0;
            rows[m.Home] = (h.Pts + hp, h.Gf + m.HomeGoals, h.Ga + m.AwayGoals,
                h.Hp + 1, h.Hgf + m.HomeGoals, h.Hga + m.AwayGoals, h.Ap, h.Agf, h.Aga);
            rows[m.Away] = (a.Pts + ap, a.Gf + m.AwayGoals, a.Ga + m.HomeGoals,
                a.Hp, a.Hgf, a.Hga, a.Ap + 1, a.Agf + m.AwayGoals, a.Aga + m.HomeGoals);
        }
        teams = rows.Count;
        if (!rows.TryGetValue(team, out var row)) return null;

        int rank = 1 + rows.Count(kv => kv.Key != team &&
            (kv.Value.Pts > row.Pts ||
             kv.Value.Pts == row.Pts && (kv.Value.Gf - kv.Value.Ga > row.Gf - row.Ga ||
                                         kv.Value.Gf - kv.Value.Ga == row.Gf - row.Ga && kv.Value.Gf > row.Gf)));
        return new TeamStanding(rank, new VenueRecord(row.Hp, row.Hgf, row.Hga), new VenueRecord(row.Ap, row.Agf, row.Aga));
    }

    // ---------------------------------------------------------------------------
    // Hörnor, kort, skott på mål
    // ---------------------------------------------------------------------------

    private sealed record StatDef(
        Func<FdMatch, int?> Home, Func<FdMatch, int?> Away,
        Func<Averages, double?> AvgHome, Func<Averages, double?> AvgAway);

    private static readonly StatDef CornersDef = new(m => m.HomeCorners, m => m.AwayCorners, a => a.HomeCorners, a => a.AwayCorners);
    private static readonly StatDef CardsDef = new(m => m.HomeCards, m => m.AwayCards, a => a.HomeCards, a => a.AwayCards);
    private static readonly StatDef SotDef = new(m => m.HomeSot, m => m.AwaySot, a => a.HomeSot, a => a.AwaySot);

    private static MatchCounts? Counts(Db db, Averages? league,
        List<FdMatch> homeHistory, string home, List<FdMatch> awayHistory, string away, DateTime asOf)
    {
        if (league is null) return null;
        CountExpectation? One(StatDef def)
        {
            if (def.AvgHome(league) is not double lh || def.AvgAway(league) is not double la) return null;
            var homeIdx = Index(db, def, homeHistory, home, asOf);
            var awayIdx = Index(db, def, awayHistory, away, asOf);
            if (homeIdx is null || awayIdx is null) return null;
            return new CountExpectation(
                Math.Round(lh * homeIdx.Value.Attack * awayIdx.Value.Defence, 2),
                Math.Round(la * awayIdx.Value.Attack * homeIdx.Value.Defence, 2));
        }

        var result = new MatchCounts(One(CornersDef), One(CardsDef), One(SotDef));
        return result.Corners is null && result.Cards is null && result.ShotsOnTarget is null ? null : result;
    }

    /// <summary>
    /// Lagets index relativt ligasnittet (1 = ligasnitt), tidsviktat och krympt mot 1:
    ///   anfall = (K + Σ w·egna/snitt) / (K + Σ w),  försvar = samma för motståndarens värden.
    /// </summary>
    private static (double Attack, double Defence)? Index(
        Db db, StatDef def, List<FdMatch> history, string team, DateTime asOf)
    {
        double attNum = CountPriorWeight, defNum = CountPriorWeight, den = CountPriorWeight;
        int used = 0;
        foreach (var m in history)
        {
            if (used >= CountMatches) break;
            if (def.Home(m) is not int hv || def.Away(m) is not int av) continue;
            if (!db.AveragesBySeason.TryGetValue($"{m.League}|{m.Season}", out var avg) ||
                def.AvgHome(avg) is not double lh || def.AvgAway(avg) is not double la || lh <= 0 || la <= 0)
                continue;

            bool isHome = m.Home == team;
            double own = isHome ? hv / lh : av / la;
            double opp = isHome ? av / la : hv / lh;
            double w = Math.Pow(0.5, Math.Max(0, (asOf - m.Date).TotalDays) / HalfLifeDays);
            attNum += w * own;
            defNum += w * opp;
            den += w;
            used++;
        }
        return used == 0 ? null : (attNum / den, defNum / den);
    }
}
