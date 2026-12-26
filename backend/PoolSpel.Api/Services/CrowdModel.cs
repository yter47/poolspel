namespace PoolSpel.Api.Services;

/// <summary>
/// Hur många andra som har samma rad.
///
/// Räknar man med att alla spelar enligt folkets fördelning, match för match, blir medvinnarna för få när
/// många skrällar går in och för många när favoriterna vinner. I verkligheten spelar vissa nästan bara
/// favoriter och andra sprider ut sig. Därför delas folket upp i fem spelartyper, som var och en
/// drar mer eller mindre åt favoriterna (andel ∝ u^(1 + Spread·z)). Tillsammans ger de exakt folkets
/// fördelning i varje match.
///
/// Dessutom är antalet medvinnare osäkert även när raden är känd. Det är slumpen i <see cref="GroupSd"/>,
/// lika för alla vinstgrupper i samma omgång eftersom de följs åt (korrelation 0,6–0,97).
///
/// Anpassad mot antalet vinnare i 33 avgjorda omgångar.
/// </summary>
/// <param name="Spread">Hur olika spelartyperna är. 0 = alla spelar likadant.</param>
/// <param name="GroupSd">Spridning (logaritmisk) i antalet medvinnare med 0, 1, 2 och 3 fel.</param>
public record CrowdModel(double Spread, IReadOnlyList<double> GroupSd)
{
    public static readonly CrowdModel Fitted = new(0.45, [0.33, 0.35, 0.27, 0.17]);

    // Gauss–Hermite med fem punkter: normalfördelad "favoritdragning"
    private static readonly double[] Nodes = [-2.85697, -1.355626, 0, 1.355626, 2.85697];

    /// <summary>Hur stor del av folket varje spelartyp är.</summary>
    public static readonly IReadOnlyList<double> Weights = [0.011257, 0.222076, 0.533334, 0.222076, 0.011257];

    private const int BalanceRounds = 60;

    public double SdFor(int misses) => misses < GroupSd.Count ? GroupSd[misses] : GroupSd.LastOrDefault();

    /// <summary>result[spelartyp][tecken] för en match. Viktat över typerna blir det folkets andelar.</summary>
    public double[][] Split(double[] shares)
    {
        var result = Nodes.Select(_ => new double[3]).ToArray();
        var log = shares.Select(s => Math.Log(s)).ToArray();

        for (int round = 0; ; round++)
        {
            for (int t = 0; t < Nodes.Length; t++)
            {
                double pull = Math.Max(0, 1 + Spread * Nodes[t]);
                double sum = 0;
                for (int o = 0; o < 3; o++) sum += result[t][o] = Math.Exp(pull * log[o]);
                for (int o = 0; o < 3; o++) result[t][o] /= sum;
            }
            if (round == BalanceRounds) return result;

            for (int o = 0; o < 3; o++)
            {
                double total = 0;
                for (int t = 0; t < Nodes.Length; t++) total += Weights[t] * result[t][o];
                log[o] += Math.Log(shares[o] / total);
            }
        }
    }
}
