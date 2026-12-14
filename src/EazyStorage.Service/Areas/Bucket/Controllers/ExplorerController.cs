using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

[Area("Bucket")]
[Authorize]
public partial class ExplorerController() : BaseController
{
    private const int DefaultPageSize = 100;

    [HttpGet("/Buckets/{bucketId:guid}/Explorer/{folderId:guid?}")]
    public async Task<IActionResult> Index(Guid bucketId, Guid? folderId, CancellationToken cancellationToken = default, [FromQuery] int page = 1)
    {
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bucketId, cancellationToken);
        if (bucket is null) return NotFound();

        ObjectFolder? currentFolder = null;
        if (folderId is not null)
        {
            currentFolder = await Db.ObjectFolders.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == folderId && x.BucketId == bucketId, cancellationToken);
            if (currentFolder is null) return NotFound();
        }

        var folders = await Db.ObjectFolders
            .AsNoTracking()
            .Where(x => x.BucketId == bucketId && x.ParentObjectFolderId == folderId
                && Db.Objects.IgnoreQueryFilters().Any(o => o.BucketId == bucketId && o.Key.StartsWith(x.Path + "/")))
            .OrderBy(x => x.Name)
            .Select(x => new BucketExplorerFolderViewModel
            {
                Id = x.Id,
                Name = x.Name,
                ShortName = x.ShortName,
                IsEmpty = false
            })
            .ToListAsync(cancellationToken);

        var objectQuery = Db.Objects
            .AsNoTracking()
            .Where(x => x.BucketId == bucketId && x.ParentObjectFolderId == folderId);

        var totalObjects = await objectQuery.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalObjects / (double)DefaultPageSize));
        var currentPage = Math.Clamp(page, 1, totalPages);

        var objects = await objectQuery
            .OrderBy(x => x.Key)
            .Skip((currentPage - 1) * DefaultPageSize)
            .Take(DefaultPageSize)
            .Select(x => new
            {
                x.Id,
                x.ShortName,
                x.Key,
                x.IsProtected,
                ContentType = x.CurrentVersion == null ? null : x.CurrentVersion.ContentType,
                Size = x.CurrentVersion == null ? 0 : x.CurrentVersion.Size,
                VersionCount = x.Versions.Count,
                CreatedUtc = x.CurrentVersion == null ? DateTime.MinValue : x.CurrentVersion.CreatedUtc
            })
            .ToListAsync(cancellationToken);

        var recycledObjects = Db.Objects.IgnoreQueryFilters()
            .Where(x => x.BucketId == bucketId && x.DeletedUtc != null);
        if (currentFolder is not null)
            recycledObjects = recycledObjects.Where(x => x.Key.StartsWith(currentFolder.Path + "/"));

        return View("Index", new BucketExplorerViewModel
        {
            Id = bucket.Id,
            Name = bucket.Name,
            Usage = new BucketStorageUsageViewModel
            {
                QuotaBytes = bucket.QuotaBytes,
                UsedBytes = bucket.UsedBytes
            },
            FolderId = folderId,
            FolderName = currentFolder?.Name,
            FolderShortName = currentFolder?.ShortName,
            RecycledObjectCount = await recycledObjects.CountAsync(cancellationToken),
            Page = currentPage,
            PageSize = DefaultPageSize,
            TotalObjects = totalObjects,
            TotalPages = totalPages,
            Breadcrumbs = await GetBreadcrumbsAsync(Db, currentFolder, cancellationToken),
            Folders = folders,
            Objects = objects.Select(x => new BucketObjectViewModel
            {
                Id = x.Id,
                Name = x.Key[(x.Key.LastIndexOf('/') + 1)..],
                ShortName = x.ShortName,
                Key = x.Key,
                IsProtected = x.IsProtected,
                ContentType = x.ContentType,
                Size = x.Size,
                VersionCount = x.VersionCount,
                CreatedUtc = x.CreatedUtc
            }).ToList()
        });
    }

    [Authorize(Roles = RoleNames.AdminOrOperator)]
    [HttpPost("/Buckets/{bucketId:guid}/Explorer/{folderId:guid}/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteFolder(Guid bucketId, Guid folderId, CancellationToken cancellationToken)
    {
        var folder = await Db.ObjectFolders
            .SingleOrDefaultAsync(x => x.Id == folderId && x.BucketId == bucketId, cancellationToken);
        if (folder is null) return NotFound();

        if (await Db.Objects.IgnoreQueryFilters().AnyAsync(x => x.BucketId == bucketId
                && x.Key.StartsWith(folder.Path + "/"), cancellationToken)
            || await Db.ObjectFolders.AnyAsync(x => x.ParentObjectFolderId == folderId, cancellationToken))
        {
            TempData["FolderDeleteError"] = "The folder must be empty before it can be deleted.";
            return RedirectToAction(nameof(Index), new { bucketId, folderId = folder.ParentObjectFolderId });
        }

        var parentFolderId = folder.ParentObjectFolderId;
        Db.ObjectFolders.Remove(folder);
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction(nameof(Index), new { bucketId, folderId = parentFolderId });
    }

    [HttpGet("/Buckets/{bucketId:guid}/{folderId:guid?}/gallery")]
    public async Task<IActionResult> Gallery(Guid bucketId, Guid? folderId, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bucketId, cancellationToken);
        if (bucket is null) return NotFound();

        ObjectFolder? currentFolder = null;
        if (folderId is not null)
        {
            currentFolder = await Db.ObjectFolders.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == folderId && x.BucketId == bucketId, cancellationToken);
            if (currentFolder is null) return NotFound();
        }

        var images = await Db.Objects
            .AsNoTracking()
            .Where(x => x.BucketId == bucketId
                && x.ParentObjectFolderId == folderId
                && x.CurrentVersion != null
                && x.CurrentVersion.ContentType.StartsWith("image/"))
            .Select(x => new
            {
                x.Id,
                x.Key,
                x.ShortName,
                VersionId = x.CurrentVersionId!.Value,
                ContentType = x.CurrentVersion!.ContentType,
                Size = x.CurrentVersion!.Size
            })
            .ToListAsync(cancellationToken);

        var items = images.Select(image => new BucketGalleryItemViewModel
        {
            ObjectId = image.Id,
            VersionId = image.VersionId,
            Name = image.Key[(image.Key.LastIndexOf('/') + 1)..],
            ShortName = image.ShortName,
            ContentType = image.ContentType,
            Size = image.Size
        }).ToList();

        return View(new BucketGalleryViewModel
        {
            Id = bucket.Id,
            Name = bucket.Name,
            FolderId = folderId,
            Breadcrumbs = await GetBreadcrumbsAsync(Db, currentFolder, cancellationToken),
            Images = items.OrderBy(x => x.Name).ToList()
        });
    }

    internal static async Task<IReadOnlyList<BucketBreadcrumbViewModel>> GetBreadcrumbsAsync(
        EazyStorage.Infrastructure.Data.StorageDbContext db, ObjectFolder? folder, CancellationToken cancellationToken)
    {
        var breadcrumbs = new List<BucketBreadcrumbViewModel>();
        while (folder is not null)
        {
            breadcrumbs.Insert(0, new BucketBreadcrumbViewModel
            {
                Id = folder.Id,
                Name = folder.Name,
                ShortName = folder.ShortName
            });
            folder = folder.ParentObjectFolderId is null
                ? null
                : await db.ObjectFolders.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == folder.ParentObjectFolderId, cancellationToken);
        }

        return breadcrumbs;
    }
}
