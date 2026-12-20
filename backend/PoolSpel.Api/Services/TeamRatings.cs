namespace PoolSpel.Api.Services;

/// <summary>Inställningar för <see cref="TeamRatings"/>.</summary>
/// <param name="HalfLifeDays">Halveringstid för gamla matchers vikt.</param>
/// <param name="PriorMatches">Krympning: antal låtsasmatcher på priorns nivå per lag.</param>
/// <param name="XgShare">Andel xG (0–1) i stället för mål när xG finns.</param>
/// <param name="NewTeamAttack">Prior för anfall hos lag utan data från tidigare säsonger (t.ex. uppflyttade).</param>
/// <param name="NewTeamDefence">Prior för försvarssvaghet hos samma lag (&gt;1 = släpper in mer).</param>
public sealed record RatingOptions(
    double HalfLifeDays = 180,
    double PriorMatches = 5,
    double XgShare = 0,
    double NewTeamAttack = 1.0,
    double NewTeamDefence = 1.0,
    int Iterations = 40)
{
    public static readonly RatingOptions Default = new();
}

/// <summary>
/// Motståndarjusterade lagstyrkor (Dixon–Coles/Maher-modell), anpassade med viktad maximum likelihood:
///
///   hemmamål ~ Poisson(bas · hemma · anfallᵢ · försvarⱼ)
///   bortamål ~ Poisson(bas · anfallⱼ · försvarᵢ)
///
/// Till skillnad från enkla snitt räknas det in vilka motståndare laget mött: tre mål mot
/// bottenlaget väger mindre än tre mål mot serieledaren. Gamla matcher tidsviktas och varje lag
/// dras mot en prior med några låtsasmatcher, så att få matcher inte ger extrema värden.
/// </summary>
public sealed class TeamRatings
{
    public double Base { get; private init; }
    public double Home { get; private init; }
    /// <summary>Anfall (&gt;1 = gör fler mål), försvar (&gt;1 = släpper in fler) och tidsviktat antal matcher.</summary>
    public IReadOnlyDictionary<string, (double Attack, double Defence, double Matches)> Teams { get; private init; } =
        new Dictionary<string, (double, double, double)>();

    /// <summary>Förväntade mål (hemma, borta), eller null om något av lagen saknas.</summary>
    public (double Lambda, double Mu)? Predict(string home, string away)
    {
        if (!Teams.TryGetValue(home, out var h) || !Teams.TryGetValue(away, out var a)) return null;
        return (Base * Home * h.Attack * a.Defence, Base * a.Attack * h.Defence);
    }

    /// <summary>
    /// Anpassar styrkor ur matcher spelade före <paramref name="asOf"/>. Returnerar null om underlaget är för litet.
    /// </summary>
    public static TeamRatings? Fit(IEnumerable<FdMatch> matches, DateTime asOf, RatingOptions? options = null)
    {
        var o = options ?? RatingOptions.Default;
        var games = new List<(int H, int A, double Gh, double Ga, double W)>();
        var index = new Dictionary<string, int>();
        var seasonsOf = new List<HashSet<string>>();
        string? latestSeason = null;
        DateTime latest = DateTime.MinValue;

        int Id(string team)
        {
            if (!index.TryGetValue(team, out var i))
            {
                index[team] = i = index.Count;
                seasonsOf.Add([]);
            }
            return i;
        }

        foreach (var m in matches)
        {
            if (m.Date >= asOf.Date) continue;
            double days = (asOf - m.Date).TotalDays;
            double w = Math.Pow(0.5, days / o.HalfLifeDays);
            if (w < 1e-3) continue;

            double gh = m.HomeGoals, ga = m.AwayGoals;
            if (o.XgShare > 0 && m.HomeXg is double hx && m.AwayXg is double ax)
            {
                gh = (1 - o.XgShare) * gh + o.XgShare * hx;
                ga = (1 - o.XgShare) * ga + o.XgShare * ax;
            }
            int hi = Id(m.Home), ai = Id(m.Away);
            seasonsOf[hi].Add(m.Season);
            seasonsOf[ai].Add(m.Season);
            games.Add((hi, ai, gh, ga, w));
            if (m.Date > latest) { latest = m.Date; latestSeason = m.Season; }
        }
        if (games.Count < 30) return null;

        int n = index.Count;
        // Lag som bara finns i innevarande säsong (uppflyttade eller nya) får en egen prior
        var priorA = new double[n];
        var priorD = new double[n];
        for (int i = 0; i < n; i++)
        {
            bool isNew = seasonsOf[i].Count == 1 && seasonsOf[i].Contains(latestSeason!);
            priorA[i] = isNew ? o.NewTeamAttack : 1.0;
            priorD[i] = isNew ? o.NewTeamDefence : 1.0;
        }

        double sumW = games.Sum(g => g.W);
        double avgHome = games.Sum(g => g.W * g.Gh) / sumW;
        double avgAway = games.Sum(g => g.W * g.Ga) / sumW;
        double bas = Math.Max(avgAway, 0.2);
        double home = Math.Clamp(avgHome / bas, 0.8, 2.0);
        double perTeam = (avgHome + avgAway) / 2;       // mål per lag och match, för priorn
        double k = o.PriorMatches * perTeam;

        var att = priorA.ToArray();
        var def = priorD.ToArray();
        var num = new double[n];
        var den = new double[n];

        for (int it = 0; it < o.Iterations; it++)
        {
            // Anfall: gjorda mål / förväntade mål med anfall = 1
            Array.Clear(num); Array.Clear(den);
            foreach (var g in games)
            {
                num[g.H] += g.W * g.Gh; den[g.H] += g.W * bas * home * def[g.A];
                num[g.A] += g.W * g.Ga; den[g.A] += g.W * bas * def[g.H];
            }
            for (int i = 0; i < n; i++) att[i] = (num[i] + k * priorA[i]) / (den[i] + k);

            // Försvar: insläppta mål / förväntade insläppta
            Array.Clear(num); Array.Clear(den);
            foreach (var g in games)
            {
                num[g.A] += g.W * g.Gh; den[g.A] += g.W * bas * home * att[g.H];
                num[g.H] += g.W * g.Ga; den[g.H] += g.W * bas * att[g.A];
            }
            for (int i = 0; i < n; i++) def[i] = (num[i] + k * priorD[i]) / (den[i] + k);

            // Hemmafördel och basnivå
            double hn = 0, hd = 0, an = 0, ad = 0;
            foreach (var g in games)
            {
                hn += g.W * g.Gh; hd += g.W * bas * att[g.H] * def[g.A];
                an += g.W * g.Ga; ad += g.W * att[g.A] * def[g.H];
            }
            home = Math.Clamp(hn / hd, 0.8, 2.0);
            bas = an / ad;
        }

        var played = new double[n];
        foreach (var g in games) { played[g.H] += g.W; played[g.A] += g.W; }
        var teams = new Dictionary<string, (double, double, double)>();
        foreach (var (name, i) in index) teams[name] = (att[i], def[i], played[i]);
        return new TeamRatings { Base = bas, Home = home, Teams = teams };
    }
}
