using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

public interface IPoissonService
{
    /// <summary>
    /// Beräknar 1X2-sannolikheter med Dixon-Coles (Poisson med korrigering för lågt målantal).
    /// Returnerar null om indata saknas eller är ogiltig.
    /// </summary>
    PoissonResult? Calculate(TeamStrengthInput? input);
}

public record PoissonResult(AnalysisProbability Probability, double LambdaHome, double LambdaAway);
