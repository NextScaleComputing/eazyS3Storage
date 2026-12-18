using EazyStorage.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Data;

public class StorageDbContext : DbContext
{
    public StorageDbContext(DbContextOptions<StorageDbContext> options) : base(options) { }

    protected StorageDbContext(DbContextOptions options) : base(options) { }

    protected virtual bool UseMySqlIndexPrefixLength => true;
    public DbSet<Bucket> Buckets => Set<Bucket>();
    public DbSet<StoredObject> Objects => Set<StoredObject>();
    public DbSet<ObjectFolder> ObjectFolders => Set<ObjectFolder>();
    public DbSet<ObjectTag> ObjectTags => Set<ObjectTag>();
    public DbSet<ObjectVersion> ObjectVersions => Set<ObjectVersion>();
    public DbSet<ObjectVersionStorageLocation> ObjectVersionStorageLocations => Set<ObjectVersionStorageLocation>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<CleanupRun> CleanupRuns => Set<CleanupRun>();
    public DbSet<CleanupFailure> CleanupFailures => Set<CleanupFailure>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<ApiKeyBucketPermission> ApiKeyBucketPermissions => Set<ApiKeyBucketPermission>();
    public DbSet<MultipartUpload> MultipartUploads => Set<MultipartUpload>();
    public DbSet<MultipartUploadPart> MultipartUploadParts => Set<MultipartUploadPart>();
    public DbSet<IntegrityScrubRun> IntegrityScrubRuns => Set<IntegrityScrubRun>();
    public DbSet<IntegrityScrubIssue> IntegrityScrubIssues => Set<IntegrityScrubIssue>();
    public DbSet<ClusterNode> ClusterNodes => Set<ClusterNode>();
    public DbSet<ClusterSetting> ClusterSettings => Set<ClusterSetting>();
    public DbSet<ClusterLease> ClusterLeases => Set<ClusterLease>();
    public DbSet<ClusterJoinToken> ClusterJoinTokens => Set<ClusterJoinToken>();
    public DbSet<PendingBlobDeletion> PendingBlobDeletions => Set<PendingBlobDeletion>();
    public DbSet<DataProtectionKeyRecord> DataProtectionKeys => Set<DataProtectionKeyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ObjectFolder>(entity =>
        {
            var pathIndex = entity.HasIndex(x => new { x.BucketId, x.Path });
            if (UseMySqlIndexPrefixLength)
                pathIndex.HasPrefixLength(0, 255);

            entity.HasOne(x => x.Bucket)
                .WithMany(x => x.ObjectFolders)
                .HasForeignKey(x => x.BucketId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.ParentObjectFolder)
                .WithMany(x => x.ChildObjectFolders)
                .HasForeignKey(x => x.ParentObjectFolderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ObjectTag>(entity =>
        {
            entity.HasQueryFilter(x => x.StoredObject!.DeletedUtc == null);

            entity.HasOne(x => x.StoredObject)
                .WithMany(x => x.Tags)
                .HasForeignKey(x => x.StoredObjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ObjectVersion>(entity =>
        {
            entity.HasQueryFilter(x => x.StoredObject!.DeletedUtc == null && x.PurgePendingUtc == null);

            entity.HasOne(x => x.StoredObject)
                .WithMany(x => x.Versions)
                .HasForeignKey(x => x.StoredObjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ObjectVersionStorageLocation>(entity =>
        {
            entity.HasQueryFilter(x => x.ObjectVersion!.StoredObject!.DeletedUtc == null && x.ObjectVersion.PurgePendingUtc == null);

            entity.Property(x => x.ReplicaState)
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.HasOne(x => x.ObjectVersion)
                .WithMany(x => x.StorageLocations)
                .HasForeignKey(x => x.ObjectVersionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StoredObject>(entity =>
        {
            entity.ToTable("StoredObjects");
            entity.HasQueryFilter(x => x.DeletedUtc == null);
            var keyIndex = entity.HasIndex(x => new { x.BucketId, x.Key });
            if (UseMySqlIndexPrefixLength)
                keyIndex.HasPrefixLength(0, 255);

            entity.HasOne(x => x.CurrentVersion)
                .WithMany()
                .HasForeignKey(x => x.CurrentVersionId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(x => x.ParentObjectFolder)
                .WithMany(x => x.StoredObjects)
                .HasForeignKey(x => x.ParentObjectFolderId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.Property(x => x.LockMode)
                .HasConversion<string>()
                .HasMaxLength(32);
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.Property(x => x.Role)
                .HasConversion<string>()
                .HasMaxLength(32);
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.ToTable("ApiKeys");
            entity.Property(x => x.GlobalPermission)
                .HasConversion<string>()
                .HasMaxLength(32);
        });

        modelBuilder.Entity<ApiKeyBucketPermission>(entity =>
        {
            entity.ToTable("ApiKeyBucketPermissions");
            entity.Property(x => x.Permission)
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.HasOne(x => x.ApiKey)
                .WithMany(x => x.BucketPermissions)
                .HasForeignKey(x => x.ApiKeyId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Bucket)
                .WithMany()
                .HasForeignKey(x => x.BucketId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MultipartUpload>(entity =>
        {
            entity.ToTable("MultipartUploads");
            entity.HasOne(x => x.Bucket)
                .WithMany()
                .HasForeignKey(x => x.BucketId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MultipartUploadPart>(entity =>
        {
            entity.ToTable("MultipartUploadParts");
            entity.HasOne(x => x.MultipartUpload)
                .WithMany(x => x.Parts)
                .HasForeignKey(x => x.MultipartUploadId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IntegrityScrubRun>(entity =>
        {
            entity.ToTable("IntegrityScrubRuns");
        });

        modelBuilder.Entity<IntegrityScrubIssue>(entity =>
        {
            entity.ToTable("IntegrityScrubIssues");
            entity.HasOne(x => x.ScrubRun)
                .WithMany(x => x.Issues)
                .HasForeignKey(x => x.ScrubRunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ClusterNode>(entity =>
        {
            entity.ToTable("ClusterNodes");
            entity.Property(x => x.Status)
                .HasConversion<string>()
                .HasMaxLength(32);
        });

        modelBuilder.Entity<ClusterSetting>(entity =>
        {
            entity.ToTable("ClusterSettings");
        });

        modelBuilder.Entity<ClusterLease>(entity =>
        {
            entity.ToTable("ClusterLeases");
        });

        modelBuilder.Entity<ClusterJoinToken>(entity =>
        {
            entity.ToTable("ClusterJoinTokens");
        });

        modelBuilder.Entity<PendingBlobDeletion>(entity =>
        {
            entity.ToTable("PendingBlobDeletions");
            var deletionIndex = entity.HasIndex(x => new { x.NodeId, x.PhysicalPath });
            if (UseMySqlIndexPrefixLength)
                deletionIndex.HasPrefixLength(0, 255);
        });

        modelBuilder.Entity<DataProtectionKeyRecord>(entity =>
        {
            entity.ToTable("DataProtectionKeys");
        });
    }
}
