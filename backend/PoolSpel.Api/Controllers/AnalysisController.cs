using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/analysis")]
public class AnalysisController : ControllerBase
{
    private readonly IDrawService _drawService;
    private readonly IFootballStatsService _statsService;
    private readonly IAnalysisService _analysisService;
    private readonly ILogger<AnalysisController> _logger;

    private static readonly HashSet<string> ValidGames =
        new(StringComparer.OrdinalIgnoreCase) { "stryktipset", "europatipset" };

    public AnalysisController(
        IDrawService drawService,
        IFootballStatsService statsService,
        IAnalysisService analysisService,
        ILogger<AnalysisController> logger)
    {
        _drawService = drawService;
        _statsService = statsService;
        _analysisService = analysisService;
        _logger = logger;
    }

    /// <summary>
    /// Analyserar aktuell omgång med statistik och Claude AI.
    /// </summary>
    [HttpPost("{game}")]
    [ProducesResponseType(typeof(List<MatchAnalysis>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<IActionResult> AnalyzeDraw(string game, [FromBody] AnalyzeRequest request)
    {
        if (!ValidGames.Contains(game))
            return BadRequest($"Ogiltigt spel '{game}'.");

        try
        {
            var draw = await _drawService.GetCurrentDrawAsync(game);

            List<MatchStats?> stats;
            if (request.IncludeStats)
            {
                var statsTasks = draw.Matches.Select(m =>
                    _statsService.GetMatchStatsAsync(m.HomeTeam, m.AwayTeam, m.StartTime));
                stats = (await Task.WhenAll(statsTasks)).ToList();
            }
            else
            {
                stats = draw.Matches.Select(_ => (MatchStats?)null).ToList();
            }

            var analyses = await _analysisService.AnalyzeDrawAsync(draw, stats);
            Response.Headers["X-Claude-Status"] = _analysisService.ClaudeStatus;
            return Ok(analyses);
        }
        catch (TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                "Analysen tog för lång tid – Claude API svarade inte i tid. Försök igen.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP-fel vid analys av {Game}", game);
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    public record AnalyzeRequest(bool IncludeStats = true);
}
