using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/version")]
public sealed class VersionController : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        var version = typeof(VersionController).Assembly.GetName().Version!.ToString();
        return Ok(new { version });
    }
}
