using System.Numerics;
using PoolSpel.Api.Models;
using PoolSpel.Api.Utilities;

namespace PoolSpel.Api.Services;

/// <summary>Sannolikheter för en match: P = vår bedömning, S = folkets andel (båda 1/X/2, summa 1).</summary>
public record MatchInput(double[] P, double[] S);

/// <summary>
/// Omgångens pott. Divisionsandelarna gäller vinstmedlen (omsättning × återbetalning),
/// nyckel = antal rätt.
/// </summary>
public record PoolContext(
    double Turnover,
    double RowPrice,
    double ReturnRate,
    double JackpotAmount,
    IReadOnlyDictionary<int, double> DivisionShares);

public interface ISystemEvaluator
{
    /// <summary>
    /// Utvärderar ett fullt system. masks[i] är en bitmask per match: 1 = "1", 2 = "X", 4 = "2".
    /// Sannolikheterna för antal rätt räknas exakt; förväntad utdelning simuleras (Monte Carlo)
    /// när en pott finns.
    /// </summary>
    SystemMetrics Evaluate(IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext? pool,
        int simulations = 20000, int seed = 20261218);
}

/// <summary>
/// Utvärdering av poolsystem.
///
/// Bästa raden i ett fullt system har k rätt exakt när k av matcherna har rätt tecken
/// med i systemet → P(antal rätt) är Poisson-binomial över täckningssannolikheterna.
///
/// Förväntad utdelning per simulerat utfall:
///   - våra rader med exakt k rätt = koefficienten för xᵏ i Π (hᵢ·x + (|Sᵢ| − hᵢ))
///   - folkets rader med exakt k rätt ~ N · PoissonBinomial(sᵢ,utfall)[k],  N = omsättning / radpris
///   - utdelning per vinnande rad = pott_k · E[1 / (w + K)],  K ~ Poisson(λ)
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
            P13: Math.Round(dist[n], 6),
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

        var (ev, byDivision) = SimulateReturn(matches, masks, pool, simulations, seed);
        return metrics with
        {
            ExpectedReturnSek = Math.Round(ev, 2),
            ExpectedRoi = cost > 0 ? Math.Round(ev / cost - 1, 4) : null,
            Simulations = simulations,
            ExpectedReturnByDivision = byDivision.ToDictionary(kv => $"{kv.Key}", kv => Math.Round(kv.Value, 2)),
        };
    }

    public static double Covered(double[] p, int mask)
    {
        double c = 0;
        for (int o = 0; o < 3; o++)
            if ((mask & (1 << o)) != 0) c += p[o];
        return c;
    }

    private static (double Ev, Dictionary<int, double> ByDivision) SimulateReturn(
        IReadOnlyList<MatchInput> matches, IReadOnlyList<int> masks, PoolContext pool, int simulations, int seed)
    {
        int n = matches.Count;
        var rng = new Random(seed);
        double publicRows = pool.Turnover / Math.Max(pool.RowPrice, 0.01);
        double prizeMoney = pool.Turnover * pool.ReturnRate;

        var divisions = pool.DivisionShares
            .Where(kv => kv.Key >= 0 && kv.Key <= n && kv.Value > 0)
            .ToDictionary(kv => kv.Key, kv => prizeMoney * kv.Value + (kv.Key == n ? pool.JackpotAmount : 0));

        var sizes = masks.Select(m => BitOperations.PopCount((uint)m)).ToArray();
        var publicHit = new double[n];
        var ours = new double[n + 1];
        var next = new double[n + 1];

        double total = 0;
        var byDivision = divisions.Keys.ToDictionary(k => k, _ => 0.0);

        for (int sim = 0; sim < simulations; sim++)
        {
            Array.Clear(ours);
            ours[0] = 1;

            for (int i = 0; i < n; i++)
            {
                int outcome = Sample(matches[i].P, rng.NextDouble());
                int hit = (masks[i] & (1 << outcome)) != 0 ? 1 : 0;
                int miss = sizes[i] - hit;
                publicHit[i] = matches[i].S[outcome];

                Array.Clear(next);
                for (int k = 0; k <= i; k++)
                {
                    if (ours[k] == 0) continue;
                    next[k] += ours[k] * miss;
                    if (hit == 1) next[k + 1] += ours[k];
                }
                (ours, next) = (next, ours);
            }

            var publicDist = ProbabilityMath.PoissonBinomial(publicHit);

            foreach (var (k, potSize) in divisions)
            {
                int w = (int)Math.Round(ours[k]);
                if (w <= 0) continue;

                double lambda = publicRows * publicDist[k];
                double payout = w * potSize * ProbabilityMath.ExpectedShare(w, lambda);
                total += payout;
                byDivision[k] += payout;
            }
        }

        foreach (var k in byDivision.Keys.ToList())
            byDivision[k] /= simulations;

        return (total / simulations, byDivision);
    }

    private static int Sample(double[] p, double u)
    {
        if (u < p[0]) return 0;
        if (u < p[0] + p[1]) return 1;
        return 2;
    }

    // -------------------------------------------------------------------------
    // Konfiguration
    // -------------------------------------------------------------------------

    /// <summary>
    /// Bygger potten för en omgång. Andelar enligt Svenska Spels spelregler
    /// (65 % återbetalning; 13/12/11/10 rätt = 40/15/12/25 % av vinstmedlen för Stryktipset
    /// och 39/22/12/25 % för Europatipset). Kan skrivas över i appsettings under "Payout:{spel}".
    /// </summary>
    public static PoolContext? FromDraw(Draw draw, IConfiguration configuration)
    {
        if (draw.Turnover <= 0) return null;

        var game = draw.Game.ToLowerInvariant();
        var section = configuration.GetSection($"Payout:{game}");

        var defaults = game == "europatipset"
            ? new Dictionary<int, double> { [13] = 0.39, [12] = 0.22, [11] = 0.12, [10] = 0.25 }
            : new Dictionary<int, double> { [13] = 0.40, [12] = 0.15, [11] = 0.12, [10] = 0.25 };

        var divisions = new Dictionary<int, double>();
        foreach (var child in section.GetSection("Divisions").GetChildren())
        {
            if (int.TryParse(child.Key, out var k) && double.TryParse(child.Value,
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var share))
                divisions[k] = share;
        }
        if (divisions.Count == 0) divisions = defaults;

        return new PoolContext(
            Turnover: (double)draw.Turnover,
            RowPrice: (double)draw.RowPrice,
            ReturnRate: section.GetValue("ReturnRate", 0.65),
            JackpotAmount: (double)draw.JackpotAmount,
            DivisionShares: divisions);
    }
}
