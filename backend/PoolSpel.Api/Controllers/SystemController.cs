using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/system")]
public class SystemController : ControllerBase
{
    private readonly IDrawService _drawService;
    private readonly IFootballStatsService _statsService;
    private readonly IAnalysisService _analysisService;
    private readonly ISystemService _systemService;
    private readonly ILogger<SystemController> _logger;

    private static readonly HashSet<string> ValidGames =
        new(StringComparer.OrdinalIgnoreCase) { "stryktipset", "europatipset" };

    public SystemController(
        IDrawService drawService,
        IFootballStatsService statsService,
        IAnalysisService analysisService,
        ISystemService systemService,
        ILogger<SystemController> logger)
    {
        _drawService = drawService;
        _statsService = statsService;
        _analysisService = analysisService;
        _systemService = systemService;
        _logger = logger;
    }

    /// <summary>
    /// Optimerar ett system för aktuell omgång baserat på Kelly-kriteriet.
    /// </summary>
    [HttpPost("{game}")]
    [ProducesResponseType(typeof(SystemSuggestion), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> OptimizeSystem(string game, [FromBody] SystemRequest request)
    {
        if (!ValidGames.Contains(game))
            return BadRequest($"Ogiltigt spel '{game}'.");

        var maxRows = request.MaxRows is > 0 ? request.MaxRows : 96;

        try
        {
            var draw = await _drawService.GetCurrentDrawAsync(game);

            var statsTasks = draw.Matches.Select(m =>
                _statsService.GetMatchStatsAsync(m.HomeTeam, m.AwayTeam, m.StartTime));
            var stats = (await Task.WhenAll(statsTasks)).ToList();

            var analyses = await _analysisService.AnalyzeDrawAsync(draw, stats);
            var suggestion = _systemService.OptimizeSystem(analyses, maxRows);

            return Ok(suggestion);
        }
        catch (TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                "Optimering tog för lång tid. Försök igen.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP-fel vid systemoptimering för {Game}", game);
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    public record SystemRequest(int MaxRows = 96);
}
