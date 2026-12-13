using EazyStorage.Infrastructure.Helper;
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
public partial class ObjectController(
    IObjectStorage objectStorage,
    IClusterBlobRouter? blobRouter = null) : BaseController
{
    private IClusterBlobRouter BlobRouter =>
        blobRouter ?? HttpContext?.RequestServices.GetService<IClusterBlobRouter>()
        ?? new EazyStorage.Service.Core.Services.SingleNodeClusterBlobRouter(objectStorage);
    [HttpGet("/Buckets/{id:guid}/objects/{objectId:guid}")]
    public async Task<IActionResult> ObjectDetails(Guid id, Guid objectId, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();

        var objectEntity = await Db.Objects.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == objectId && x.BucketId == id, cancellationToken);
        if (objectEntity is null) return NotFound();

        var key = objectEntity.Key;
        var storedObject = await StorageService.GetAsync(bucket.Name, key, cancellationToken);
        if (storedObject?.CurrentVersion is null) return NotFound();

        var versions = await StorageService.GetVersionsAsync(bucket.Name, key, cancellationToken);

        EazyStorage.Infrastructure.Entities.ObjectFolder? currentFolder = null;
        if (objectEntity.ParentObjectFolderId is not null)
        {
            currentFolder = await Db.ObjectFolders.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == objectEntity.ParentObjectFolderId, cancellationToken);
        }

        return View("Index", new BucketObjectDetailViewModel
        {
            BucketId = id,
            ObjectId = objectId,
            BucketName = bucket.Name,
            Key = key,
            ShortName = objectEntity.ShortName,
            IsProtected = objectEntity.IsProtected,
            LockMode = objectEntity.LockMode,
            RetainUntilUtc = objectEntity.RetainUntilUtc,
            ProtectionChangedUtc = objectEntity.ProtectionChangedUtc,
            ProtectionChangedBy = objectEntity.ProtectionChangedBy,
            ProtectionReason = objectEntity.ProtectionReason,
            ContentType = storedObject.CurrentVersion.ContentType,
            Size = storedObject.CurrentVersion.Size,
            CreatedUtc = storedObject.CurrentVersion.CreatedUtc,
            FolderId = objectEntity.ParentObjectFolderId,
            Breadcrumbs = await ExplorerController.GetBreadcrumbsAsync(Db, currentFolder, cancellationToken),
            Versions = versions.Select(version => new BucketObjectVersionViewModel
            {
                Id = version.Id,
                ContentType = version.ContentType,
                Size = version.Size,
                CreatedUtc = version.CreatedUtc,
                SourceAccessKey = version.SourceAccessKey,
                IsCurrent = version.Id == storedObject.CurrentVersionId
            }).ToList()
        });
    }

    [Authorize(Roles = RoleNames.AdminOrOperator)]
    [HttpPost("/Buckets/{id:guid}/objects/{objectId:guid}/shortname")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateShortName(Guid id, Guid objectId, UpdateShortNameViewModel model, CancellationToken cancellationToken)
    {
        var objectEntity = await Db.Objects.SingleOrDefaultAsync(x => x.Id == objectId && x.BucketId == id, cancellationToken);
        if (objectEntity is null) return NotFound();

        objectEntity.ShortName = string.IsNullOrWhiteSpace(model.ShortName) ? null : model.ShortName.Trim();
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction(nameof(ObjectDetails), new { id, objectId });
    }

    [HttpGet("/Buckets/{id:guid}/objects/{objectId:guid}/versions/{versionId:guid}")]
    public Task<IActionResult> DownloadVersion(Guid id, Guid objectId, Guid versionId, CancellationToken cancellationToken = default) =>
        GetVersion(id, objectId, versionId, true, cancellationToken);

    [HttpGet("/Buckets/{id:guid}/objects/{objectId:guid}/versions/{versionId:guid}/preview")]
    public Task<IActionResult> PreviewVersion(Guid id, Guid objectId, Guid versionId, CancellationToken cancellationToken = default) =>
        GetVersion(id, objectId, versionId, false, cancellationToken);

    private async Task<IActionResult> GetVersion(Guid id, Guid objectId, Guid versionId, bool download, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();

        var objectEntity = await Db.Objects.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == objectId && x.BucketId == id, cancellationToken);
        if (objectEntity is null) return NotFound();

        var key = objectEntity.Key;
        var version = await StorageService.GetVersionAsync(bucket.Name, key, versionId, cancellationToken);
        if (version is null) return NotFound();

        var stream = await BlobRouter.OpenReadAsync(version, cancellationToken);
        if (stream is null) return NotFound();

        return download
            ? File(stream, version.ContentType, Path.GetFileName(key))
            : File(stream, version.ContentType);
    }

    private static bool IsValidObjectKey(string key) => ObjectKeyValidator.IsValid(key);
}
