namespace PoolSpel.Api.Services;

/// <summary>
/// Målmodell för Oddset-marknader: en Dixon-Coles-resultatmatris P(hemma = i, borta = j)
/// som alla målmarknader (1X2, över/under, båda gör mål, handikapp, lagets mål) räknas ur.
///
/// Dessutom: marginalborttagning för godtyckligt antal utfall, logaritmisk pool och
/// anpassning av förväntade mål (λ, μ) till marknadens 1X2 och över/under 2,5.
/// </summary>
public static class GoalModel
{
    public const int MaxGoals = 10;

    /// <summary>Normaliserad resultatmatris [hemmamål, bortamål].</summary>
    public static double[,] ScoreMatrix(double lambda, double mu, double rho)
    {
        var ph = Pmf(lambda);
        var pa = Pmf(mu);
        var m = new double[MaxGoals + 1, MaxGoals + 1];
        double total = 0;
        for (int i = 0; i <= MaxGoals; i++)
            for (int j = 0; j <= MaxGoals; j++)
            {
                double p = ph[i] * pa[j] * Tau(i, j, lambda, mu, rho);
                m[i, j] = p;
                total += p;
            }
        for (int i = 0; i <= MaxGoals; i++)
            for (int j = 0; j <= MaxGoals; j++)
                m[i, j] /= total;
        return m;
    }

    /// <summary>Sannolikheten att resultatet uppfyller <paramref name="predicate"/>(hemmamål, bortamål).</summary>
    public static double Prob(double[,] m, Func<int, int, bool> predicate)
    {
        double s = 0;
        for (int i = 0; i <= MaxGoals; i++)
            for (int j = 0; j <= MaxGoals; j++)
                if (predicate(i, j)) s += m[i, j];
        return s;
    }

    public static double[] OneXTwo(double[,] m) =>
        [Prob(m, (h, a) => h > a), Prob(m, (h, a) => h == a), Prob(m, (h, a) => h < a)];

    /// <summary>
    /// Marginalborttagning med potensmetoden för n utfall: hitta k så att Σ (1/oddsᵢ)^k = 1.
    /// Favoriter behåller mer av sin andel än skrällar (motverkar favorit–skräll-snedvridningen).
    /// </summary>
    public static double[] Devig(IReadOnlyList<double> odds)
    {
        var q = odds.Select(o => 1.0 / o).ToArray();
        if (q.Length == 1) return q;
        double lo = 0.2, hi = 10;
        for (int it = 0; it < 80; it++)
        {
            double k = (lo + hi) / 2;
            double sum = q.Sum(x => Math.Pow(x, k));
            if (sum > 1) lo = k; else hi = k;
        }
        double kk = (lo + hi) / 2;
        var p = q.Select(x => Math.Pow(x, kk)).ToArray();
        double t = p.Sum();
        return p.Select(x => x / t).ToArray();
    }

    /// <summary>Logaritmisk pool av två fördelningar över samma utfall: p ∝ a^wa · b^wb.</summary>
    public static double[] LogPool(double[] a, double wa, double[] b, double wb)
    {
        var raw = a.Select((x, i) => Math.Exp(wa * Math.Log(Math.Max(x, 1e-6)) + wb * Math.Log(Math.Max(b[i], 1e-6)))).ToArray();
        double t = raw.Sum();
        return raw.Select(x => x / t).ToArray();
    }

    /// <summary>
    /// Anpassar (λ, μ) så att modellens 1X2 och P(över 2,5) ligger så nära marknaden som möjligt
    /// (minsta kvadrat, grovt rutnät och sedan förfining).
    /// </summary>
    public static (double Lambda, double Mu) FitToMarket(double[] oneXTwo, double? over25, double rho)
    {
        double Loss(double l, double u)
        {
            var m = ScoreMatrix(l, u, rho);
            var x = OneXTwo(m);
            double e = 0;
            for (int i = 0; i < 3; i++) e += (x[i] - oneXTwo[i]) * (x[i] - oneXTwo[i]);
            if (over25 is { } o)
            {
                double d = Prob(m, (h, a) => h + a >= 3) - o;
                e += d * d;
            }
            return e;
        }

        (double l, double u, double e) best = (1.4, 1.1, double.MaxValue);
        for (double l = 0.2; l <= 4.0; l += 0.1)
            for (double u = 0.2; u <= 4.0; u += 0.1)
            {
                double e = Loss(l, u);
                if (e < best.e) best = (l, u, e);
            }

        var (bl, bu, _) = best;
        for (double l = Math.Max(0.1, bl - 0.1); l <= bl + 0.1; l += 0.01)
            for (double u = Math.Max(0.1, bu - 0.1); u <= bu + 0.1; u += 0.01)
            {
                double e = Loss(l, u);
                if (e < best.e) best = (l, u, e);
            }

        return (Math.Round(best.l, 3), Math.Round(best.u, 3));
    }

    private static double Tau(int i, int j, double lambda, double mu, double rho) => (i, j) switch
    {
        (0, 0) => Math.Max(0, 1 - lambda * mu * rho),
        (0, 1) => Math.Max(0, 1 + lambda * rho),
        (1, 0) => Math.Max(0, 1 + mu * rho),
        (1, 1) => Math.Max(0, 1 - rho),
        _ => 1.0,
    };

    private static double[] Pmf(double lambda)
    {
        var pmf = new double[MaxGoals + 1];
        pmf[0] = Math.Exp(-lambda);
        for (int k = 1; k <= MaxGoals; k++)
            pmf[k] = pmf[k - 1] * lambda / k;
        return pmf;
    }
}
