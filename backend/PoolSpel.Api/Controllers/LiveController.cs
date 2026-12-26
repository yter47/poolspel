using Microsoft.AspNetCore.Mvc;
using PoolSpel.Api.Models;
using PoolSpel.Api.Services;

namespace PoolSpel.Api.Controllers;

[ApiController]
[Route("api")]
public class LiveController(LiveService live) : ControllerBase
{
    /// <summary>Spelade kuponger vars omgång har stängt, med ställningen just nu.</summary>
    [HttpGet("live")]
    [ProducesResponseType(typeof(List<LiveCoupon>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLive() => Ok(await live.GetCouponsAsync());

    /// <summary>Sådant som användaren kan ha glömt.</summary>
    [HttpGet("todo")]
    [ProducesResponseType(typeof(List<TodoItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTodo() => Ok(await live.GetTodoAsync());
}
