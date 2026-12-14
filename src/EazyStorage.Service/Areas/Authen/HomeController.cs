using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authorization;

// ...existing using directives...

[AllowAnonymous]
// ...existing controller attributes...
public class HomeController : BaseController
{
    // ...existing code...
}