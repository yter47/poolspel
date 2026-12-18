using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/outcomes")]
public class OutcomesController(IOutcomeService outcomeService, ILogger<OutcomesController> logger) : ControllerBase
{
    /// <summary>
    /// Hämtar resultat från Svenska Spels API och beräknar systemresultat.
    /// Triggas manuellt av användaren via "Hämta resultat"-knappen.
    /// </summary>
    [HttpPost("{roundId:int}/fetch")]
    [ProducesResponseType(typeof(OutcomeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> FetchOutcome(int roundId)
    {
        try
        {
            var result = await outcomeService.FetchAndStoreOutcomeAsync(roundId);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning("Kunde inte hämta resultat för omgång {RoundId}: {Message}", roundId, ex.Message);
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Oväntat fel vid hämtning av resultat för omgång {RoundId}", roundId);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "Svenska Spels API svarade inte." });
        }
    }

    [HttpGet("{roundId:int}")]
    [ProducesResponseType(typeof(OutcomeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetOutcome(int roundId)
    {
        var outcome = await outcomeService.GetOutcomeAsync(roundId);
        return outcome is null ? NotFound() : Ok(outcome);
    }

    /// <summary>
    /// Manuell override av ett enskilt events tecken (1/X/2).
    /// Används när Svenska Spels API saknar resultat för en match.
    /// Räknar om systemresultat automatiskt.
    /// </summary>
    [HttpPatch("{roundId:int}/events/{eventNumber:int}")]
    [ProducesResponseType(typeof(OutcomeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PatchEventOutcome(int roundId, int eventNumber, [FromBody] PatchEventOutcomeRequest request)
    {
        try
        {
            var result = await outcomeService.PatchEventOutcomeAsync(roundId, eventNumber, request.Sign);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }
}
