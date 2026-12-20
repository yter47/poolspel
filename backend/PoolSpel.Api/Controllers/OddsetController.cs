using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/oddset")]
public class OddsetController : ControllerBase
{
    private readonly IOddsetService _oddset;
    private readonly ILogger<OddsetController> _logger;

    public OddsetController(IOddsetService oddset, ILogger<OddsetController> logger)
    {
        _oddset = oddset;
        _logger = logger;
    }

    /// <summary>Fotbollsligor med kommande matcher, populära först.</summary>
    [HttpGet("leagues")]
    [ProducesResponseType(typeof(List<OddsetLeague>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetLeagues() => Run(async () => Ok(await _oddset.GetLeaguesAsync()));

    /// <summary>Kommande matcher i en liga, t.ex. path=england/premier_league.</summary>
    [HttpGet("events")]
    [ProducesResponseType(typeof(List<OddsetEvent>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetEvents([FromQuery] string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !OddsetService.IsValidPath(path))
            return Task.FromResult<IActionResult>(BadRequest("Ogiltig liga."));
        return Run(async () => Ok(await _oddset.GetEventsAsync(path)));
    }

    /// <summary>Spel per match för de valda matcherna (högst <see cref="OddsetService.MaxEvents"/>).</summary>
    [HttpPost("analyze")]
    [ProducesResponseType(typeof(List<OddsetMatchAnalysis>), StatusCodes.Status200OK)]
    public Task<IActionResult> Analyze([FromBody] AnalyzeRequest request)
    {
        if (request.EventIds is not { Count: > 0 })
            return Task.FromResult<IActionResult>(BadRequest("Välj minst en match."));
        if (request.EventIds.Count > OddsetService.MaxEvents)
            return Task.FromResult<IActionResult>(BadRequest($"Högst {OddsetService.MaxEvents} matcher åt gången."));

        return Run(async () =>
        {
            var result = await _oddset.AnalyzeAsync(request.EventIds, request.IncludeStats, request.BetTypes, request.UseClaude);
            Response.Headers["X-Claude-Status"] = _oddset.ClaudeStatus;
            if (_oddset.SharpStatus.Remaining is int left)
                Response.Headers["X-Sharp-Remaining"] = left.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Ok(result);
        });
    }

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Det tog för lång tid. Försök igen.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Oddset-anrop misslyckades");
            return StatusCode(StatusCodes.Status502BadGateway, "Kunde inte hämta odds från Oddset just nu.");
        }
    }

    /// <param name="BetTypes">"result", "goals", "player", "corners", "cards" och/eller "shots". Tomt = alla.</param>
    /// <param name="UseClaude">false = bara modellen (gratis värdesökning, inga Claude-anrop).</param>
    public record AnalyzeRequest(
        List<long> EventIds, bool IncludeStats = true, List<string>? BetTypes = null, bool UseClaude = true);
}
