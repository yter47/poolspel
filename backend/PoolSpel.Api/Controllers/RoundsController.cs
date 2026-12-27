using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/rounds")]
public class RoundsController(IRoundService roundService, ManualSystemService manual, ILogger<RoundsController> logger) : ControllerBase
{
    [HttpPost("upsert")]
    [ProducesResponseType(typeof(RoundDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Upsert([FromBody] UpsertRoundRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DrawNumber) || string.IsNullOrWhiteSpace(request.GameType))
            return BadRequest("DrawNumber och GameType krävs.");

        var result = await roundService.UpsertRoundAsync(request);
        return Ok(result);
    }

    [HttpGet]
    [ProducesResponseType(typeof(List<RoundDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRounds([FromQuery] string? game)
    {
        var rounds = await roundService.GetRoundsAsync(game);
        return Ok(rounds);
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(RoundDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRound(int id)
    {
        var round = await roundService.GetRoundAsync(id);
        return round is null ? NotFound() : Ok(round);
    }

    /// <summary>Lagen i omgången, även efter spelstopp.</summary>
    [HttpGet("{id:int}/matches")]
    [ProducesResponseType(typeof(List<RoundMatchDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> GetMatches(int id)
    {
        try
        {
            var matches = await manual.GetMatchesAsync(id);
            return matches is null ? NotFound() : Ok(matches);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Kunde inte hämta matcherna i omgång {RoundId}", id);
            return StatusCode(StatusCodes.Status502BadGateway, "Svenska Spel svarar inte. Försök igen.");
        }
    }
}
