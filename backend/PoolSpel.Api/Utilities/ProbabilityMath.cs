using PoolSpel.Api.Models;

namespace PoolSpel.Api.Utilities;

/// <summary>
/// Ren matematik för sannolikheter i 1X2-format. Inga beroenden – lätt att enhetstesta.
/// Index-konvention: 0 = "1" (hemma), 1 = "X", 2 = "2" (borta).
/// </summary>
public static class ProbabilityMath
{
    public static readonly string[] Signs = ["1", "X", "2"];

    private const double Floor = 1e-6;

    // -------------------------------------------------------------------------
    // Konverteringar
    // -------------------------------------------------------------------------

    public static int SignIndex(string sign) => sign.ToUpperInvariant() switch
    {
        "1" => 0,
        "X" => 1,
        "2" => 2,
        _ => throw new ArgumentException($"Okänt tecken '{sign}'.", nameof(sign))
    };

    public static double[] ToArray(AnalysisProbability p) => [p.Home, p.Draw, p.Away];

    public static AnalysisProbability FromArray(IReadOnlyList<double> a) => new(a[0], a[1], a[2]);

    public static double Get(AnalysisProbability p, string sign) => ToArray(p)[SignIndex(sign)];

    public static AnalysisProbability Normalize(IReadOnlyList<double> values)
    {
        var clipped = values.Select(v => double.IsFinite(v) ? Math.Max(v, Floor) : Floor).ToArray();
        var sum = clipped.Sum();
        return new AnalysisProbability(clipped[0] / sum, clipped[1] / sum, clipped[2] / sum);
    }

    public static AnalysisProbability Round(AnalysisProbability p, int decimals = 4) =>
        new(Math.Round(p.Home, decimals), Math.Round(p.Draw, decimals), Math.Round(p.Away, decimals));

    // -------------------------------------------------------------------------
    // Marknadssannolikheter
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tar bort spelbolagets marginal med potensmetoden: hitta k ≥ 1 så att Σ (1/odds)^k = 1
    /// och sätt p = (1/odds)^k. Jämfört med proportionell normalisering flyttas mer av
    /// marginalen till skrällarna, vilket korrigerar favorit–skräll-biasen.
    /// Returnerar null om oddsen saknas eller är ogiltiga.
    /// </summary>
    public static AnalysisProbability? DevigPower(decimal home, decimal draw, decimal away)
    {
        if (home <= 1m || draw <= 1m || away <= 1m) return null;

        double[] q = [1.0 / (double)home, 1.0 / (double)draw, 1.0 / (double)away];
        double booksum = q.Sum();

        // Ingen (eller negativ) marginal – potensmetoden är inte definierad, normalisera rakt av
        if (booksum <= 1.0) return Normalize(q);

        // f(k) = Σ q^k − 1 är strikt avtagande i k eftersom alla q < 1 → bisektion
        double lo = 1.0, hi = 1.0;
        while (q.Sum(x => Math.Pow(x, hi)) > 1.0 && hi < 64) hi *= 2;

        for (int iter = 0; iter < 100; iter++)
        {
            double mid = (lo + hi) / 2;
            if (q.Sum(x => Math.Pow(x, mid)) > 1.0) lo = mid; else hi = mid;
        }

        double k = (lo + hi) / 2;
        return Normalize(q.Select(x => Math.Pow(x, k)).ToArray());
    }

    /// <summary>Spelbolagets marginal (överrund), t.ex. 0.07 = 7 %.</summary>
    public static double? Overround(decimal home, decimal draw, decimal away)
    {
        if (home <= 1m || draw <= 1m || away <= 1m) return null;
        return 1.0 / (double)home + 1.0 / (double)draw + 1.0 / (double)away - 1.0;
    }

    // -------------------------------------------------------------------------
    // Sammanvägning
    // -------------------------------------------------------------------------

    /// <summary>
    /// Logaritmisk pool: p ∝ Π pᵢ^wᵢ. Vikterna normaliseras så att de summerar till 1.
    /// Till skillnad från ett linjärt medel tar den hänsyn till att källorna är
    /// "säkra" i olika grad och ger kalibrerade resultat när källorna är oberoende.
    /// </summary>
    public static AnalysisProbability LogPool(IEnumerable<(AnalysisProbability Prob, double Weight)> sources)
    {
        var list = sources.Where(s => s.Weight > 0).ToList();
        if (list.Count == 0) throw new ArgumentException("Minst en källa med positiv vikt krävs.", nameof(sources));

        double wSum = list.Sum(s => s.Weight);
        var log = new double[3];
        foreach (var (prob, weight) in list)
        {
            var a = ToArray(prob);
            for (int i = 0; i < 3; i++)
                log[i] += weight / wSum * Math.Log(Math.Max(a[i], Floor));
        }

        double max = log.Max();
        return Normalize(log.Select(l => Math.Exp(l - max)).ToArray());
    }

    /// <summary>
    /// Krymper en bedömning mot folkets andelar: p' ∝ p^weight · folket^(1 − weight).
    /// weight = 1 ger bedömningen oförändrad, 0 ger folkets andelar.
    /// </summary>
    public static double[] ShrinkToPublic(double[] p, double[] shares, double weight)
    {
        var pooled = p.Select((x, i) => Math.Pow(Math.Max(x, Floor), weight) * Math.Pow(Math.Max(shares[i], Floor), 1 - weight)).ToArray();
        double sum = pooled.Sum();
        return pooled.Select(x => x / sum).ToArray();
    }

    // -------------------------------------------------------------------------
    // Utvärdering (lägre = bättre för alla tre)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Ranked Probability Score – standardmåttet för fotboll eftersom 1/X/2 är ordnade
    /// (ett X ligger "närmare" en hemmaseger än en bortaseger gör).
    /// RPS = ½ Σₖ₌₁² (Σⱼ≤ₖ (pⱼ − oⱼ))²
    /// </summary>
    public static double Rps(AnalysisProbability p, int outcomeIndex)
    {
        var a = ToArray(p);
        double cumP = 0, cumO = 0, sum = 0;
        for (int k = 0; k < 2; k++)
        {
            cumP += a[k];
            cumO += k == outcomeIndex ? 1 : 0;
            sum += (cumP - cumO) * (cumP - cumO);
        }
        return sum / 2;
    }

    public static double LogLoss(AnalysisProbability p, int outcomeIndex) =>
        -Math.Log(Math.Max(ToArray(p)[outcomeIndex], Floor));

    public static double Brier(AnalysisProbability p, int outcomeIndex)
    {
        var a = ToArray(p);
        double sum = 0;
        for (int i = 0; i < 3; i++)
        {
            double o = i == outcomeIndex ? 1 : 0;
            sum += (a[i] - o) * (a[i] - o);
        }
        return sum;
    }

    // -------------------------------------------------------------------------
    // Fördelningar
    // -------------------------------------------------------------------------

    /// <summary>
    /// Poisson-binomialfördelning: P(exakt k lyckade) för oberoende försök med
    /// olika sannolikheter. result[k] för k = 0..n.
    /// </summary>
    public static double[] PoissonBinomial(IReadOnlyList<double> probs)
    {
        var dist = new double[probs.Count + 1];
        dist[0] = 1.0;
        for (int i = 0; i < probs.Count; i++)
        {
            double p = probs[i];
            for (int k = i + 1; k >= 1; k--)
                dist[k] = dist[k] * (1 - p) + dist[k - 1] * p;
            dist[0] *= 1 - p;
        }
        return dist;
    }

    /// <summary>P(X ≥ k) ur en fördelning given som result[k].</summary>
    public static double AtLeast(double[] dist, int k)
    {
        if (k <= 0) return 1.0;
        double sum = 0;
        for (int i = k; i < dist.Length; i++) sum += dist[i];
        return sum;
    }

    /// <summary>
    /// E[1 / (w + K)] där K ~ Poisson(λ). Ger den förväntade andelen av en vinstpott
    /// per vinnande rad när man själv har w vinnande rader och andra har K st.
    /// För w = 1 blir detta (1 − e^−λ)/λ.
    /// </summary>
    public static double ExpectedShare(int w, double lambda)
    {
        if (w <= 0) return 0;
        if (lambda <= 1e-12) return 1.0 / w;
        if (lambda > 200) return 1.0 / (w + lambda);   // normalapproximation räcker gott

        int maxK = (int)Math.Ceiling(lambda + 12 * Math.Sqrt(lambda) + 30);
        double term = Math.Exp(-lambda);   // P(K = 0)
        double sum = term / w;
        for (int k = 1; k <= maxK; k++)
        {
            term *= lambda / k;
            sum += term / (w + k);
        }
        return sum;
    }
}
