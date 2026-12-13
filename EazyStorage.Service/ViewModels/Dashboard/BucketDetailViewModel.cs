namespace EazyStorage.Service.ViewModels.Dashboard;

using System.ComponentModel.DataAnnotations;

public class BucketOverviewViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public DateTime CreatedUtc { get; init; }
    public int ObjectCount { get; init; }
    public int FolderCount { get; init; }
    public long TotalSize { get; init; }
}

public class BucketBreadcrumbViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? ShortName { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(ShortName) ? Name : ShortName;
}

public class BucketExplorerViewModel
{
    public BucketStorageUsageViewModel? Usage { get; init; }
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public Guid? FolderId { get; init; }
    public string? FolderName { get; init; }
    public string? FolderShortName { get; init; }
    public int RecycledObjectCount { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 100;
    public int TotalObjects { get; init; }
    public int TotalPages { get; init; } = 1;
    public required IReadOnlyList<BucketBreadcrumbViewModel> Breadcrumbs { get; init; }
    public required IReadOnlyList<BucketExplorerFolderViewModel> Folders { get; init; }
    public required IReadOnlyList<BucketObjectViewModel> Objects { get; init; }
}

public class BucketNavigationViewModel
{
    public required Guid BucketId { get; init; }
    public Guid? FolderId { get; init; }
}

public class BucketExplorerFolderViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? ShortName { get; init; }
    public bool IsEmpty { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(ShortName) ? Name : ShortName;
}

public class BucketObjectViewModel
{
    public bool IsProtected { get; init; }
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? ShortName { get; init; }
    public required string Key { get; init; }
    public string? ContentType { get; init; }
    public long Size { get; init; }
    public int VersionCount { get; init; }
    public DateTime CreatedUtc { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(ShortName) ? Name : ShortName;
}

public class BucketGalleryViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public Guid? FolderId { get; init; }
    public required IReadOnlyList<BucketBreadcrumbViewModel> Breadcrumbs { get; init; }
    public required IReadOnlyList<BucketGalleryItemViewModel> Images { get; init; }
}

public class BucketGalleryItemViewModel
{
    public required Guid ObjectId { get; init; }
    public required Guid VersionId { get; init; }
    public required string Name { get; init; }
    public string? ShortName { get; init; }
    public required string ContentType { get; init; }
    public long Size { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(ShortName) ? Name : ShortName;
}

public class UpdateShortNameViewModel
{
    [StringLength(255)]
    public string? ShortName { get; set; }
}

public class UpdateFolderShortNameViewModel
{
    [StringLength(255)]
    public string? ShortName { get; set; }
}

public class BucketObjectDetailViewModel
{
    public bool IsProtected { get; init; }
    public EazyStorage.Infrastructure.Entities.ObjectLockMode LockMode { get; init; }
    public DateTime? RetainUntilUtc { get; init; }
    public DateTime? ProtectionChangedUtc { get; init; }
    public string? ProtectionChangedBy { get; init; }
    public string? ProtectionReason { get; init; }
    public required Guid BucketId { get; init; }
    public required Guid ObjectId { get; init; }
    public required string BucketName { get; init; }
    public required string Key { get; init; }
    public string? ShortName { get; init; }
    public required string ContentType { get; init; }
    public long Size { get; init; }
    public DateTime CreatedUtc { get; init; }
    public Guid? FolderId { get; init; }
    public required IReadOnlyList<BucketBreadcrumbViewModel> Breadcrumbs { get; init; }
    public required IReadOnlyList<BucketObjectVersionViewModel> Versions { get; init; }
}

public class BucketObjectVersionViewModel
{
    public required Guid Id { get; init; }
    public required string ContentType { get; init; }
    public long Size { get; init; }
    public string? SourceAccessKey { get; init; }
    public DateTime CreatedUtc { get; init; }
    public bool IsCurrent { get; init; }
}
