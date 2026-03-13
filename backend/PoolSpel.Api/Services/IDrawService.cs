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
}
