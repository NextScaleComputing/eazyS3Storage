using EazyStorage.Infrastructure.Helper;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

public partial class ExplorerController
{
    [Authorize(Roles = RoleNames.AdminOrOperator)]
    [HttpPost("/Buckets/{bucketId:guid}/Explorer/{folderId:guid}/shortname")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateFolderShortName(Guid bucketId, Guid folderId, UpdateFolderShortNameViewModel model, CancellationToken cancellationToken)
    {
        var folder = await Db.ObjectFolders.SingleOrDefaultAsync(x => x.Id == folderId && x.BucketId == bucketId, cancellationToken);
        if (folder is null) return NotFound();

        folder.ShortName = string.IsNullOrWhiteSpace(model.ShortName) ? null : model.ShortName.Trim();
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction(nameof(Index), new { bucketId, folderId });
    }

    [Authorize(Roles = RoleNames.AdminOrOperator)]
    [HttpPost("/Buckets/{bucketId:guid}/Explorer/upload")]
    [HttpPost("/Buckets/{bucketId:guid}/Explorer/{folderId:guid}/upload")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Upload(Guid bucketId, Guid? folderId, IFormFileCollection files, CancellationToken cancellationToken)
    {
        if (files.Count == 0 || files.All(file => file.Length == 0)) return BadRequest("Select at least one file to upload.");

        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bucketId, cancellationToken);
        if (bucket is null) return NotFound();

        var prefix = await GetFolderPrefixAsync(bucketId, folderId, cancellationToken);
        if (prefix is null) return NotFound();

        foreach (var file in files.Where(file => file.Length > 0))
        {
            var fileName = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(fileName)) return BadRequest("A file name is invalid.");

            var key = prefix + fileName;
            if (!ObjectKeyValidator.IsValid(key)) return BadRequest("The resulting object key is invalid.");

            await using var stream = file.OpenReadStream();
            EazyStorage.Infrastructure.Entities.StoredObject storedObject;
            try
            {
                storedObject = await StorageService.PutAsync(bucket.Name, key,
                    string.IsNullOrWhiteSpace(file.ContentType) ? MediaTypeHeaderValue.Parse("application/octet-stream").ToString() : file.ContentType,
                    stream, cancellationToken);
            }
            catch (Exception exception) when (exception is Core.Models.StorageQuotaExceededException or Core.Models.StorageDiskSpaceException)
            {
                TempData["UploadError"] = $"Upload stopped at '{fileName}'. {exception.Message} Files uploaded earlier in this request were retained.";
                return RedirectToAction(nameof(Index), new { bucketId, folderId });
            }
            await AuditLogs.WriteAsync("DashboardObjectUpload", bucketId: bucketId,
                objectId: storedObject.Id, objectVersionId: storedObject.CurrentVersionId,
                details: $"Key={key}; ContentLength={file.Length}", cancellationToken: cancellationToken);
        }

        return RedirectToAction(nameof(Index), new { bucketId, folderId });
    }

    private async Task<string?> GetFolderPrefixAsync(Guid bucketId, Guid? folderId, CancellationToken cancellationToken)
    {
        if (folderId is null) return string.Empty;

        var folder = await Db.ObjectFolders.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == folderId && x.BucketId == bucketId, cancellationToken);
        return folder is null ? null : folder.Path.TrimEnd('/') + "/";
    }
}
