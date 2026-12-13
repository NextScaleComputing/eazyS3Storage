using EazyStorage.Service.Controllers;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

[Area("Bucket")]
[Authorize]
public partial class HomeController() : BaseController
{
    [HttpGet("/Buckets/{id:guid}")]
    public async Task<IActionResult> Index(Guid id, CancellationToken cancellationToken)
    {
       return Redirect($"/Buckets/{id}/Explorer");
    }
}
