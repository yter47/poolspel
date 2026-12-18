using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Dixon-Coles-modell för fotbollsmatcher.
///
/// 1. Relativa styrkor mot ligasnittet:
///      attack_h  = hemmalagets gjorda (hemma)     / ligans hemmamål
///      försvar_b = bortalagets insläppta (borta)  / ligans hemmamål
///      attack_b  = bortalagets gjorda (borta)     / ligans bortamål
///      försvar_h = hemmalagets insläppta (hemma)  / ligans bortamål
///
/// 2. Förväntade mål (hemmaplansfördelen ligger redan i ligans hemma-/bortasnitt):
///      λ = attack_h × försvar_b × ligans hemmamål
///      μ = attack_b × försvar_h × ligans bortamål
///
/// 3. P(i, j) = τ(i, j) × Pois(i; λ) × Pois(j; μ), där τ korrigerar 0-0, 1-0, 0-1 och 1-1:
///      τ(0,0) = 1 − λμρ,  τ(0,1) = 1 + λρ,  τ(1,0) = 1 + μρ,  τ(1,1) = 1 − ρ
///    Med ρ &lt; 0 ökar sannolikheten för 0-0 och 1-1, vilket rättar till att vanlig
///    Poisson underskattar oavgjort.
///
/// Referens: Dixon &amp; Coles (1997), "Modelling Association Football Scores and
/// Inefficiencies in the Football Betting Market".
/// </summary>
public class PoissonService : IPoissonService
{
    private const int MaxGoals = 10;
    private const double MinLambda = 0.15;
    private const double MaxLambda = 5.0;

    private readonly double _rho;

    public PoissonService(IConfiguration configuration)
    {
        _rho = configuration.GetValue("Model:DixonColesRho", -0.10);
    }

    /// <summary>Konstruktor för tester.</summary>
    public PoissonService(double rho) => _rho = rho;

    /// <inheritdoc />
    public PoissonResult? Calculate(TeamStrengthInput? input)
    {
        if (input is null) return null;
        if (input.LeagueHomeGoals <= 0 || input.LeagueAwayGoals <= 0) return null;
        if (input.HomeScored <= 0 || input.HomeConceded <= 0 ||
            input.AwayScored <= 0 || input.AwayConceded <= 0)
            return null;

        double attackHome = input.HomeScored / input.LeagueHomeGoals;
        double defenceAway = input.AwayConceded / input.LeagueHomeGoals;
        double attackAway = input.AwayScored / input.LeagueAwayGoals;
        double defenceHome = input.HomeConceded / input.LeagueAwayGoals;

        double lambda = Math.Clamp(attackHome * defenceAway * input.LeagueHomeGoals, MinLambda, MaxLambda);
        double mu = Math.Clamp(attackAway * defenceHome * input.LeagueAwayGoals, MinLambda, MaxLambda);

        var probs = OutcomeProbabilities(lambda, mu, _rho);
        return new PoissonResult(
            new AnalysisProbability(Math.Round(probs[0], 4), Math.Round(probs[1], 4), Math.Round(probs[2], 4)),
            Math.Round(lambda, 3),
            Math.Round(mu, 3));
    }

    /// <summary>1X2-sannolikheter för givna λ (hemma) och μ (borta).</summary>
    public static double[] OutcomeProbabilities(double lambda, double mu, double rho)
    {
        var pHome = PoissonPmf(lambda);
        var pAway = PoissonPmf(mu);

        double home = 0, draw = 0, away = 0;
        for (int i = 0; i <= MaxGoals; i++)
        {
            for (int j = 0; j <= MaxGoals; j++)
            {
                double p = pHome[i] * pAway[j] * Tau(i, j, lambda, mu, rho);
                if (i > j) home += p;
                else if (i == j) draw += p;
                else away += p;
            }
        }

        double total = home + draw + away;
        return [home / total, draw / total, away / total];
    }

    private static double Tau(int i, int j, double lambda, double mu, double rho) => (i, j) switch
    {
        (0, 0) => Math.Max(0, 1 - lambda * mu * rho),
        (0, 1) => Math.Max(0, 1 + lambda * rho),
        (1, 0) => Math.Max(0, 1 + mu * rho),
        (1, 1) => Math.Max(0, 1 - rho),
        _ => 1.0
    };

    private static double[] PoissonPmf(double lambda)
    {
        var pmf = new double[MaxGoals + 1];
        pmf[0] = Math.Exp(-lambda);
        for (int k = 1; k <= MaxGoals; k++)
            pmf[k] = pmf[k - 1] * lambda / k;
        return pmf;
    }
}
