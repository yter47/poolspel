using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

/// <summary>
/// Exponerar omgångar från Stryktipset och Europatipset.
/// </summary>
[ApiController]
[Route("api/draws")]
public class DrawController : ControllerBase
{
    private readonly IDrawService _drawService;
    private readonly ILogger<DrawController> _logger;

    // Tillåtna spelnamn
    private static readonly HashSet<string> ValidGames =
        new(StringComparer.OrdinalIgnoreCase) { "stryktipset", "europatipset" };

    public DrawController(IDrawService drawService, ILogger<DrawController> logger)
    {
        _drawService = drawService;
        _logger = logger;
    }

    /// <summary>
    /// Hämtar den aktuella öppna omgången med matcher och odds.
    /// </summary>
    /// <param name="game">stryktipset eller europatipset</param>
    [HttpGet("{game}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> GetCurrentDraw(string game)
    {
        if (!ValidGames.Contains(game))
            return BadRequest($"Ogiltigt spel '{game}'. Tillåtna värden: stryktipset, europatipset.");

        try
        {
            var draw = await _drawService.GetCurrentDrawAsync(game);
            return Ok(draw);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Kunde inte nå Svenska Spels API för spel: {Game}", game);
            return StatusCode(StatusCodes.Status502BadGateway,
                "Kunde inte hämta data från Svenska Spels API. Försök igen senare.");
        }
    }

    /// <summary>
    /// Hämtar alla tillgängliga omgångar för ett spel.
    /// </summary>
    /// <param name="game">stryktipset eller europatipset</param>
    [HttpGet("{game}/all")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> GetAllDraws(string game)
    {
        if (!ValidGames.Contains(game))
            return BadRequest($"Ogiltigt spel '{game}'. Tillåtna värden: stryktipset, europatipset.");

        try
        {
            var draws = await _drawService.GetDrawsAsync(game);
            return Ok(draws);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Kunde inte nå Svenska Spels API för spel: {Game}", game);
            return StatusCode(StatusCodes.Status502BadGateway,
                "Kunde inte hämta data från Svenska Spels API. Försök igen senare.");
        }
    }
}
