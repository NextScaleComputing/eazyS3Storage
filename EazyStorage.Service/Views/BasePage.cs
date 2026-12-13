using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.Extensions.DependencyInjection;

namespace EazyStorage.Service.Views;

public abstract class BasePage<TModel> : RazorPage<TModel>
{
    protected StorageDbContext Db => Context.RequestServices.GetRequiredService<StorageDbContext>();

    protected IStorageService StorageService => Context.RequestServices.GetRequiredService<IStorageService>();

    protected static string FormatBytes(long bytes) => ByteSizeFormatter.Format(bytes);
}
