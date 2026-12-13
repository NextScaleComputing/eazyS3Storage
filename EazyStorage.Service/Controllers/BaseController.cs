using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Controllers;

public abstract class BaseController : Controller
{
    protected StorageDbContext Db => HttpContext.RequestServices.GetRequiredService<StorageDbContext>();

    protected IStorageService StorageService => HttpContext.RequestServices.GetRequiredService<IStorageService>();
    protected IAuditLogWriter AuditLogs => HttpContext.RequestServices.GetRequiredService<IAuditLogWriter>();
}
