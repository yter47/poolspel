using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/rounds")]
public class RoundsController(IRoundService roundService, ILogger<RoundsController> logger) : ControllerBase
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
}
