using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api/saved-systems")]
public class SavedSystemsController(ISavedSystemService savedSystemService, ManualSystemService manual) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType(typeof(SavedSystemDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SaveSystem([FromBody] SaveSystemRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest("Systemet måste ha ett namn.");
        if (request.TotalRows <= 0)
            return BadRequest("Ogiltigt antal rader.");

        try
        {
            var result = await savedSystemService.SaveSystemAsync(request);
            return CreatedAtAction(nameof(GetSystem), new { id = result.Id }, result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>Lägger in ett system som redan är inlämnat men inte sparades.</summary>
    [HttpPost("manual")]
    [ProducesResponseType(typeof(SavedSystemDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> SaveManual([FromBody] ManualSystemRequest request)
    {
        try
        {
            var id = await manual.SaveAsync(request);
            return CreatedAtAction(nameof(GetSystem), new { id }, await savedSystemService.GetSystemAsync(id));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, "Svenska Spel svarar inte. Försök igen.");
        }
    }

    [HttpGet]
    [ProducesResponseType(typeof(List<SystemOverviewDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSystems([FromQuery] string? game)
    {
        var systems = await savedSystemService.GetSystemsAsync(game);
        return Ok(systems);
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(SavedSystemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSystem(int id)
    {
        var system = await savedSystemService.GetSystemAsync(id);
        return system is null ? NotFound() : Ok(system);
    }

    /// <summary>Markerar om systemet faktiskt spelades.</summary>
    [HttpPatch("{id:int}/played")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetPlayed(int id, [FromBody] SetPlayedRequest request) =>
        await savedSystemService.SetPlayedAsync(id, request.Played) ? NoContent() : NotFound();

    [HttpGet("overview")]
    [ProducesResponseType(typeof(OverviewResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOverview([FromQuery] string? game)
    {
        var overview = await savedSystemService.GetOverviewAsync(game);
        return Ok(overview);
    }

    [HttpGet("accuracy")]
    [ProducesResponseType(typeof(AccuracyStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAccuracy([FromQuery] string? game)
    {
        var stats = await savedSystemService.GetAccuracyStatsAsync(game);
        return Ok(stats);
    }
}
