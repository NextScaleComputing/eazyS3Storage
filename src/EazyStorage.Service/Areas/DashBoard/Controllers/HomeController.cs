using EazyStorage.Service.Controllers;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.DashBoard.Controllers;

[Area("DashBoard")]
[Authorize]
public partial class HomeController : BaseController
{
    [HttpGet("/Dashboard")]
    public async Task<IActionResult> Dashboard(CancellationToken cancellationToken)
    {
        return View("Index", new DashboardViewModel
        {
            BucketCount = await Db.Buckets.CountAsync(cancellationToken),
            ApiKeyCount = await Db.ApiKeys.CountAsync(x => x.RevokedUtc == null, cancellationToken),
            UserCount = await Db.Users.CountAsync(cancellationToken)
        });
    }

    [HttpGet("/DashBoard/Home/Index")]
    public IActionResult Index()
    {
        return Redirect("/Buckets");
    }
}