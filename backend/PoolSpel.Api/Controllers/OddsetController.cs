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

        if (!BookmakerOddsService.IsValidChoice(request.Bookmaker))
            return Task.FromResult<IActionResult>(BadRequest("Okänt spelbolag."));

        return Run(async () =>
        {
            var result = await _oddset.AnalyzeAsync(request.EventIds, request.IncludeStats, request.BetTypes, request.UseClaude,
                request.Bookmaker);
            Response.Headers["X-Claude-Status"] = _oddset.ClaudeStatus;
            if (_oddset.SharpStatus.Remaining is int left)
                Response.Headers["X-Sharp-Remaining"] = left.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Ok(result);
        });
    }

    /// <summary>
    /// Värdesökning: alla matcher i de valda ligorna som startar inom perioden (UTC), utan Claude.
    /// Kostar 2 anrop per liga hos odds-API:t (cachas 10 minuter).
    /// </summary>
    [HttpPost("scan")]
    [ProducesResponseType(typeof(OddsetScanResult), StatusCodes.Status200OK)]
    public Task<IActionResult> Scan([FromBody] ScanRequest request)
    {
        if (request.Paths is not { Count: > 0 })
            return Task.FromResult<IActionResult>(BadRequest("Välj minst en liga."));
        if (request.Paths.Count > OddsetService.MaxScanLeagues)
            return Task.FromResult<IActionResult>(BadRequest($"Högst {OddsetService.MaxScanLeagues} ligor åt gången."));
        if (request.Paths.Any(p => !OddsetService.IsValidPath(p)))
            return Task.FromResult<IActionResult>(BadRequest("Ogiltig liga."));
        var from = request.From.ToUniversalTime();
        var to = request.To.ToUniversalTime();
        if (to <= from || to - from > TimeSpan.FromDays(14))
            return Task.FromResult<IActionResult>(BadRequest("Välj en period på högst 14 dagar."));

        return Run(async () => Ok(await _oddset.ScanAsync(request.Paths, from, to)));
    }

    /// <summary>
    /// Valfri nyhetskoll av plusspel med Claude och webbsökning (kostar Claude-krediter).
    /// Ändrar inte värdet – flaggar bara OK / Varning / Avstå med motivering och källa.
    /// </summary>
    [HttpPost("news-check")]
    [ProducesResponseType(typeof(NewsCheckResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> NewsCheck([FromBody] NewsCheckRequest request,
        [FromServices] NewsCheckService news)
    {
        if (request.Bets is not { Count: > 0 }) return BadRequest("Välj minst ett spel.");
        if (request.Bets.Count > NewsCheckService.MaxBets)
            return BadRequest($"Högst {NewsCheckService.MaxBets} spel åt gången.");
        var result = await news.CheckAsync(request.Bets);
        Response.Headers["X-Claude-Status"] = result.ClaudeStatus;
        return Ok(result);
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
    public record NewsCheckRequest(List<NewsCheckBet> Bets);

    public record ScanRequest(List<string> Paths, DateTime From, DateTime To);

    public record AnalyzeRequest(
        List<long> EventIds, bool IncludeStats = true, List<string>? BetTypes = null, bool UseClaude = true,
        string? Bookmaker = null);
}
