using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

/// <summary>Speldagboken: kuponger som användaren har lagt.</summary>
[ApiController]
[Route("api/oddset/bets")]
public class OddsetDiaryController(OddsetDiaryService diary) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(OddsetDiaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get() => Ok(await diary.GetAsync());

    [HttpPost]
    [ProducesResponseType(typeof(OddsetBetDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Save([FromBody] SaveOddsetBetRequest request) =>
        Run(async () => await diary.SaveAsync(request));

    /// <summary>Sparar en kupong som skrivs in för hand, även efter att matchen har spelats.</summary>
    [HttpPost("manual")]
    [ProducesResponseType(typeof(OddsetBetDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SaveManual([FromBody] SaveManualBetRequest request) =>
        Run(async () => await diary.SaveManualAsync(request));

    /// <summary>Rättar spelbolag, insats, spelformer och odds.</summary>
    [HttpPut("{id:int}")]
    [ProducesResponseType(typeof(OddsetBetDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Update(int id, [FromBody] UpdateOddsetBetRequest request) =>
        Run(() => diary.UpdateAsync(id, request));

    /// <summary>Sätter resultat per spel. null öppnar spelet igen.</summary>
    [HttpPut("{id:int}/results")]
    [ProducesResponseType(typeof(OddsetBetDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetResults(int id, [FromBody] SetOddsetResultsRequest request) =>
        Run(() => diary.SetResultsAsync(id, request));

    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(int id) =>
        await diary.DeleteAsync(id) ? NoContent() : NotFound("Kupongen finns inte längre.");

    private async Task<IActionResult> Run(Func<Task<OddsetBetDto?>> action)
    {
        try
        {
            return await action() is { } bet ? Ok(bet) : NotFound("Kupongen finns inte längre.");
        }
        catch (OddsetDiaryException ex)
        {
            return BadRequest(ex.Message);
        }
    }
}
