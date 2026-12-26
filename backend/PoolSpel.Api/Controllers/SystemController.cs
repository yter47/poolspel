using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/system")]
public class SystemController : ControllerBase
{
    private const int MaxAllowedRows = 20000;

    private readonly IDrawService _drawService;
    private readonly IFootballStatsService _statsService;
    private readonly IAnalysisService _analysisService;
    private readonly ISystemService _systemService;
    private readonly PoolForecastService _forecastService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SystemController> _logger;

    private static readonly HashSet<string> ValidGames =
        new(StringComparer.OrdinalIgnoreCase) { "stryktipset", "europatipset" };

    public SystemController(
        IDrawService drawService,
        IFootballStatsService statsService,
        IAnalysisService analysisService,
        ISystemService systemService,
        PoolForecastService forecastService,
        IConfiguration configuration,
        ILogger<SystemController> logger)
    {
        _drawService = drawService;
        _statsService = statsService;
        _analysisService = analysisService;
        _systemService = systemService;
        _forecastService = forecastService;
        _configuration = configuration;
        _logger = logger;
    }

    [HttpPost("{game}")]
    [ProducesResponseType(typeof(OptimizationResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> OptimizeSystem(string game, [FromBody] SystemRequest request)
    {
        if (!ValidGames.Contains(game))
            return BadRequest($"Ogiltigt spel '{game}'.");

        var maxRows = Math.Clamp(request.MaxRows is > 0 ? request.MaxRows : 96, 1, MaxAllowedRows);
        double? risk = request.Risk is { } r ? Math.Clamp(r, 0, 1) : null;

        try
        {
            var draw = await _drawService.GetCurrentDrawAsync(game);

            var statsTasks = draw.Matches.Select(m =>
                _statsService.GetMatchStatsAsync(m.HomeTeam, m.AwayTeam, m.StartTime));
            var stats = (await Task.WhenAll(statsTasks)).ToList();

            // Claude-justeringarna cachas per omgång, så omoptimering med annan budget är snabb
            var analyses = await _analysisService.AnalyzeDrawAsync(draw, stats);
            var pool = SystemEvaluator.FromDraw(draw, _configuration, await _forecastService.GetAsync(draw));
            var suggestion = _systemService.OptimizeSystem(analyses, maxRows, request.OverriddenEvents, risk, pool);

            return Ok(new OptimizationResult(suggestion, analyses));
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

    /// <param name="Risk">0–1 (0 = värde/skrällar, 1 = säkrast). null = automatiskt (högst förväntad återbetalning).</param>
    public record SystemRequest(int MaxRows = 96, List<MatchOverride>? OverriddenEvents = null, double? Risk = null);
}
