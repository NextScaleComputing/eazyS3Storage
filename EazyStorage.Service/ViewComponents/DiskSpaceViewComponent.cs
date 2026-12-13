using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.ViewComponents;

public sealed class DiskSpaceViewComponent(DiskSpaceGuard guard) : ViewComponent
{
    public IViewComponentResult Invoke() => View(guard.GetStatus());
}
