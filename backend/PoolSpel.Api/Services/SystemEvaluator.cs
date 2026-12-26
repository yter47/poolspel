using System.Numerics;
using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>Sannolikheter för en match: P = vår bedömning, S = folkets andel (båda 1/X/2, summa 1).</summary>
public record MatchInput(double[] P, double[] S);

/// <summary>
/// Omgångens pott. Divisionsandelarna gäller vinstmedlen (omsättning × återbetalning),
/// nyckel = antal rätt. Ger en vinstgrupp mindre än MinPayoutSek per rad betalas den inte ut.
/// </summary>
/// <param name="Turnover">Omsättningen vid spelstopp, alltså den väntade när omgången är öppen.</param>
/// <param name="JackpotAmount">Extra pengar i potten för alla rätt (jackpot eller rullpott).</param>
/// <param name="Crowd">Medvinnarnas spelsätt. null = alla spelar enligt folkets fördelning, utan extra slump.</param>
/// <param name="WholeKronor">Vinsten per rad avrundas nedåt till hela kronor, som hos Svenska Spel.</param>
/// <param name="Forecast">Vad vi vet om omsättningen och rullpotten. null = Turnover är känd.</param>
public record PoolContext(
    double Turnover,
    double RowPrice,
    double ReturnRate,
    double JackpotAmount,
    IReadOnlyDictionary<int, double> DivisionShares,
    double MinPayoutSek = 0,
    CrowdModel? Crowd = null,
    bool WholeKronor = false,
    PoolForecast? Forecast = null);

public interface ISystemEvaluator
{
    /// <summary>
    /// Utvärderar ett fullt system. masks[i] är en bitmask per match: 1 = "1", 2 = "X", 4 = "2".
    /// Sannolikheterna för antal rätt räknas exakt; förväntad utdelning simuleras (Monte Carlo)
    /// när en pott finns.
    /// </summary>
    SystemMetrics Evaluate(IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext? pool,
        int simulations = 20000, int seed = 20261218);

    /// <summary>Förväntad återbetalning minus insats, i andel av insatsen, vid olika omsättningar. Tom utan pott.</summary>
    IReadOnlyList<double> RoiAt(IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext pool,
        IReadOnlyList<double> turnovers, int simulations = 20000, int seed = 20261218);
}

/// <summary>
/// Utvärdering av poolsystem.
///
/// Bästa raden i ett fullt system har k rätt exakt när k av matcherna har rätt tecken
/// med i systemet → P(antal rätt) är Poisson-binomial över täckningssannolikheterna.
///
/// Förväntad utdelning per simulerat utfall:
///   - våra rader med exakt k rätt = koefficienten för xᵏ i Π (hᵢ·x + (|Sᵢ| − hᵢ))
///   - folkets rader med exakt k rätt ~ N · PoissonBinomial(sᵢ,utfall)[k],  N = omsättning / radpris,
///     sammanvägt över spelartyperna och med slump enligt <see cref="CrowdModel"/>
///   - utdelning per vinnande rad = pott_k · E[1 / (w + K)],  K ~ Poisson(λ), eller 0 under minimiutdelningen
///
/// Simuleringen är stratifierad efter antal missar (matcher där rätt tecken inte är med i systemet).
/// 13 rätt är så sällsynt att raka dragningar nästan bara mäter slumpen. Därför dras lika många utfall
/// för varje antal missar som kan ge vinst, och varje grupp viktas med sin exakta sannolikhet.
///
/// Att andra vinnare modelleras som Poisson gör att extrema skrällrader inte övervärderas
/// (en ensam vinnare får hela potten, inte "oändligt" mycket).
/// </summary>
public class SystemEvaluator : ISystemEvaluator
{
    public SystemMetrics Evaluate(IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext? pool,
        int simulations = 20000, int seed = 20261218)
    {
        int n = matches.Count;
        long rows = 1;
        var coverage = new double[n];
        for (int i = 0; i < n; i++)
        {
            rows *= BitOperations.PopCount((uint)masks[i]);
            coverage[i] = Covered(matches[i].P, masks[i]);
        }

        var dist = ProbabilityMath.PoissonBinomial(coverage);
        double cost = rows * (pool?.RowPrice ?? 1.0);

        var metrics = new SystemMetrics(
            P13: dist[n],   // avrundas först vid visning, 1 på 5 miljoner får inte bli 0
            P12Plus: Math.Round(ProbabilityMath.AtLeast(dist, n - 1), 5),
            P11Plus: Math.Round(ProbabilityMath.AtLeast(dist, n - 2), 5),
            P10Plus: Math.Round(ProbabilityMath.AtLeast(dist, n - 3), 5),
            ExpectedBestCorrect: Math.Round(coverage.Sum(), 2),
            CostSek: cost,
            ExpectedReturnSek: null,
            ExpectedRoi: null,
            TurnoverSek: pool?.Turnover,
            Simulations: 0,
            ExpectedReturnByDivision: null);

        if (pool is null || pool.Turnover <= 0 || simulations <= 0)
            return metrics;

        var (byDivision, profitChance) = SimulateReturn(matches, masks, pool, [pool.Turnover], cost, simulations, seed)[0];
        double ev = byDivision.Values.Sum();
        return metrics with
        {
            ExpectedReturnSek = Math.Round(ev, 2),
            ExpectedRoi = cost > 0 ? Math.Round(ev / cost - 1, 4) : null,
            Simulations = simulations,
            ExpectedReturnByDivision = byDivision.ToDictionary(kv => $"{kv.Key}", kv => Math.Round(kv.Value, 2)),
            ProfitChance = Math.Round(profitChance, 4),
            RoiWithoutTop = cost > 0 ? Math.Round((ev - byDivision.GetValueOrDefault(n)) / cost - 1, 4) : null,
        };
    }

    public IReadOnlyList<double> RoiAt(IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext pool,
        IReadOnlyList<double> turnovers, int simulations = 20000, int seed = 20261218)
    {
        double cost = masks.Aggregate(1.0, (rows, m) => rows * BitOperations.PopCount((uint)m)) * pool.RowPrice;
        if (cost <= 0 || simulations <= 0) return [];
        return SimulateReturn(matches, masks, pool, turnovers, cost, simulations, seed)
            .Select(r => r.ByDivision.Values.Sum() / cost - 1)
            .ToList();
    }

    public static double Covered(double[] p, int mask)
    {
        double c = 0;
        for (int o = 0; o < 3; o++)
            if ((mask & (1 << o)) != 0) c += p[o];
        return c;
    }

    private sealed record SimulatedReturn(Dictionary<int, double> ByDivision, double ProfitChance);

    private sealed record Division(int Correct, int Misses, double Pot, double Sd);

    /// <summary>
    /// Ett resultat per omsättning. Alla räknas på samma dragna utfall, så skillnaden mellan dem är inte slump.
    /// </summary>
    private static List<SimulatedReturn> SimulateReturn(
        IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext pool,
        IReadOnlyList<double> turnovers, double cost, int simulations, int seed)
    {
        int n = matches.Count;
        var rng = new Random(seed);

        // Potten per krona i omsättning; jackpot och rullpott läggs på nedan
        var divisions = pool.DivisionShares
            .Where(kv => kv.Key >= 0 && kv.Key <= n && kv.Value > 0)
            .Select(kv => new Division(kv.Key, n - kv.Key, pool.ReturnRate * kv.Value, pool.Crowd?.SdFor(n - kv.Key) ?? 0))
            .ToArray();
        var value = new double[turnovers.Count, divisions.Length];
        var profit = new double[turnovers.Count];

        List<SimulatedReturn> Result() => turnovers
            .Select((_, t) => new SimulatedReturn(
                divisions.Select((d, i) => (d.Correct, Value: value[t, i])).ToDictionary(x => x.Correct, x => x.Value),
                profit[t]))
            .ToList();
        if (divisions.Length == 0) return Result();

        var sizes = masks.Select(m => BitOperations.PopCount((uint)m)).ToArray();
        var coverage = matches.Select((m, i) => Covered(m.P, masks[i])).ToArray();

        // Fler missar än så här kan inte ge vinst
        int maxMisses = divisions.Max(d => d.Misses);
        var missProb = MissProbabilities(coverage, maxMisses);
        var strata = Enumerable.Range(0, maxMisses + 1).Where(j => missProb[0, j] > 0).ToList();
        if (strata.Count == 0) return Result();
        int perStratum = Math.Max(1, simulations / strata.Count);

        // crowd[match][spelartyp][tecken]
        var crowd = matches.Select(m => pool.Crowd?.Split(m.S) ?? [m.S]).ToArray();
        IReadOnlyList<double> crowdWeights = pool.Crowd is null ? [1.0] : CrowdModel.Weights;
        int types = crowdWeights.Count;

        var outcome = new int[n];
        var ours = new double[n + 1];
        var next = new double[n + 1];
        var typeMisses = new double[maxMisses + 1];
        var publicMisses = new double[maxMisses + 1];

        foreach (int misses in strata)
        {
            double weight = missProb[0, misses] / perStratum;

            for (int sim = 0; sim < perStratum; sim++)
            {
                Array.Clear(ours);
                ours[0] = 1;
                int left = misses;

                for (int i = 0; i < n; i++)
                {
                    // P(miss i den här matchen | exakt "left" missar i matcherna som är kvar)
                    bool miss = left > 0 &&
                        rng.NextDouble() < (1 - coverage[i]) * missProb[i + 1, left - 1] / missProb[i, left];
                    if (miss) left--;

                    outcome[i] = Sample(matches[i].P, miss ? ~masks[i] & 7 : masks[i], rng.NextDouble());

                    int hit = miss ? 0 : 1;
                    Array.Clear(next);
                    for (int k = 0; k <= i; k++)
                    {
                        if (ours[k] == 0) continue;
                        next[k] += ours[k] * (sizes[i] - hit);
                        next[k + 1] += ours[k] * hit;
                    }
                    (ours, next) = (next, ours);
                }

                // Andel av folkets rader med exakt j fel
                Array.Clear(publicMisses);
                for (int type = 0; type < types; type++)
                {
                    Array.Clear(typeMisses);
                    typeMisses[0] = 1;
                    for (int i = 0; i < n; i++)
                    {
                        double p = crowd[i][type][outcome[i]];
                        for (int j = maxMisses; j >= 1; j--)
                            typeMisses[j] = typeMisses[j] * p + typeMisses[j - 1] * (1 - p);
                        typeMisses[0] *= p;
                    }
                    for (int j = 0; j <= maxMisses; j++) publicMisses[j] += crowdWeights[type] * typeMisses[j];
                }

                double z = pool.Crowd is null ? 0 : Normal(rng);

                for (int t = 0; t < turnovers.Count; t++)
                {
                    double publicRows = turnovers[t] / Math.Max(pool.RowPrice, 0.01);
                    double payout = 0;
                    for (int d = 0; d < divisions.Length; d++)
                    {
                        var (correct, wrong, potPerSek, sd) = divisions[d];
                        int w = (int)Math.Round(ours[correct]);
                        if (w <= 0) continue;

                        double others = publicRows * publicMisses[wrong] * (sd > 0 ? Math.Exp(sd * z - sd * sd / 2) : 1);
                        double pot = potPerSek * turnovers[t] + (wrong == 0 ? pool.JackpotAmount : 0);
                        double perRow = pot * ProbabilityMath.ExpectedShare(w, others);
                        if (perRow < pool.MinPayoutSek) continue;
                        if (pool.WholeKronor) perRow = Math.Floor(perRow);

                        payout += w * perRow;
                        value[t, d] += weight * w * perRow;
                    }
                    if (payout > cost) profit[t] += weight;
                }
            }
        }

        return Result();
    }

    private static double Normal(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());

    /// <summary>result[i, j] = P(exakt j missar i matcherna i..n−1), för j = 0..maxMisses.</summary>
    private static double[,] MissProbabilities(double[] coverage, int maxMisses)
    {
        int n = coverage.Length;
        var result = new double[n + 1, maxMisses + 1];
        result[n, 0] = 1;
        for (int i = n - 1; i >= 0; i--)
        {
            // Avrundning kan annars ge en försumbar men positiv chans att missa en helgardering
            double miss = 1 - coverage[i] < 1e-12 ? 0 : 1 - coverage[i];
            for (int j = 0; j <= maxMisses; j++)
                result[i, j] = coverage[i] * result[i + 1, j] + (j > 0 ? miss * result[i + 1, j - 1] : 0);
        }
        return result;
    }

    /// <summary>Drar ett tecken bland dem i masken, i proportion till sannolikheterna.</summary>
    private static int Sample(double[] p, int mask, double u)
    {
        u *= Covered(p, mask);
        int last = 0;
        for (int o = 0; o < 3; o++)
        {
            if ((mask & (1 << o)) == 0) continue;
            last = o;
            if (u < p[o]) break;
            u -= p[o];
        }
        return last;
    }

    // -------------------------------------------------------------------------
    // Konfiguration
    // -------------------------------------------------------------------------

    /// <summary>
    /// Pengar i potten för 13 rätt utöver omsättningens egen del. Svenska Spels jackpotbelopp har varit tomt i alla
    /// svar vi sett, så det är inte känt om det är hela potten eller bara tillägget. Det läses som hela potten,
    /// eftersom motsatsen skulle kunna räkna samma pengar två gånger. Rullpotten ingår också i den.
    /// </summary>
    private static double ExtraMoney(double jackpot, double turnover, PayoutRules rules, double rollover) =>
        Math.Max(rollover, jackpot - turnover * rules.ReturnRate * rules.DivisionShares[rules.DivisionShares.Keys.Max()]);

    /// <summary>Bygger potten för en omgång.</summary>
    /// <param name="forecast">Väntad omsättning och rullpott. Utan dem räknas potten på omsättningen just nu.</param>
    public static PoolContext? FromDraw(Draw draw, IConfiguration configuration, PoolForecast? forecast = null)
    {
        double turnover = Math.Max((double)draw.Turnover, forecast?.ExpectedTurnover ?? 0);
        if (turnover <= 0) return null;

        var rules = PayoutRules.For(draw.Game, configuration);
        return new PoolContext(
            Turnover: turnover,
            RowPrice: (double)draw.RowPrice,
            ReturnRate: rules.ReturnRate,
            JackpotAmount: ExtraMoney((double)draw.JackpotAmount, turnover, rules, forecast?.Rollover ?? 0),
            DivisionShares: rules.DivisionShares,
            MinPayoutSek: rules.MinPayoutSek,
            Crowd: CrowdModel.Fitted,
            WholeKronor: true,
            Forecast: forecast ?? new PoolForecast((double)draw.Turnover, null, null, 0));
    }
}

/// <summary>Hur ett spel delar ut pengarna. Nyckeln i DivisionShares är antal rätt.</summary>
public record PayoutRules(double ReturnRate, IReadOnlyDictionary<int, double> DivisionShares, double MinPayoutSek)
{
    /// <summary>
    /// Vinstgrupper under en gräns betalas inte ut. I 19 avgjorda omgångar hösten 2026 var högsta
    /// nollade belopp 13,38 kr och lägsta utbetalda 17,37 kr, så 15 kr är en uppskattning.
    /// </summary>
    private const double DefaultMinPayoutSek = 15;

    /// <summary>
    /// Andelar enligt Svenska Spels spelregler (65 % återbetalning; 13/12/11/10 rätt = 40/15/12/25 % av
    /// vinstmedlen för Stryktipset och 39/22/12/25 % för Europatipset). Kan skrivas över i appsettings
    /// under "Payout:{spel}".
    /// </summary>
    public static PayoutRules For(string game, IConfiguration configuration)
    {
        game = game.ToLowerInvariant();
        var section = configuration.GetSection($"Payout:{game}");

        var divisions = new Dictionary<int, double>();
        foreach (var child in section.GetSection("Divisions").GetChildren())
        {
            if (int.TryParse(child.Key, out var k) && double.TryParse(child.Value,
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var share))
                divisions[k] = share;
        }
        if (divisions.Count == 0)
            divisions = game == "europatipset"
                ? new() { [13] = 0.39, [12] = 0.22, [11] = 0.12, [10] = 0.25 }
                : new() { [13] = 0.40, [12] = 0.15, [11] = 0.12, [10] = 0.25 };

        return new PayoutRules(section.GetValue("ReturnRate", 0.65), divisions,
            section.GetValue("MinPayoutSek", DefaultMinPayoutSek));
    }
}
