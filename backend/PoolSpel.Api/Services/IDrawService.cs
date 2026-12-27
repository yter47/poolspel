using PoolSpel.Api.Models;

namespace PoolSpel.Api.Services;

/// <summary>
/// Tjänst för att hämta omgångar från Svenska Spel.
/// </summary>
public interface IDrawService
{
    /// <summary>
    /// Hämtar den aktuella (senaste öppna) omgången för ett givet spel.
    /// </summary>
    /// <param name="game">Spelets namn: "stryktipset" eller "europatipset"</param>
    Task<Draw> GetCurrentDrawAsync(string game);

    /// <summary>
    /// Hämtar alla tillgängliga omgångar för ett givet spel.
    /// </summary>
    /// <param name="game">Spelets namn: "stryktipset" eller "europatipset"</param>
    Task<List<Draw>> GetDrawsAsync(string game);

    /// <summary>Lagen i en omgång, även efter spelstopp. Tom lista om Svenska Spel inte har kvar omgången.</summary>
    Task<List<RoundMatchDto>> GetRoundMatchesAsync(string game, string drawNumber);
}
