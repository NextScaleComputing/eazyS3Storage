using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class InitialPostgres : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ApiKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AccessKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SecretHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SecretCiphertext = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    PreviousSecretHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    PreviousSecretCiphertext = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    PreviousSecretExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AllBuckets = table.Column<bool>(type: "boolean", nullable: false),
                    GlobalPermission = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsSystemManaged = table.Column<bool>(type: "boolean", nullable: false),
                    IsSuspended = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedReason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastUsedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastRotatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Action = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Actor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: true),
                    ObjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    ObjectVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientIpAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Details = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Buckets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    QuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    UsedBytes = table.Column<long>(type: "bigint", nullable: false),
                    ObjectExpirationDays = table.Column<int>(type: "integer", nullable: true),
                    RecycleRetentionDaysOverride = table.Column<int>(type: "integer", nullable: true),
                    MaxRecentVersionsOverride = table.Column<int>(type: "integer", nullable: true),
                    MaxOlderVersionsOverride = table.Column<int>(type: "integer", nullable: true),
                    CorsRulesJson = table.Column<string>(type: "text", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Buckets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CleanupFailures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstFailedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastFailedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupFailures", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CleanupRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PurgedObjects = table.Column<int>(type: "integer", nullable: false),
                    PrunedVersions = table.Column<int>(type: "integer", nullable: false),
                    ReclaimedBytes = table.Column<long>(type: "bigint", nullable: false),
                    FailureCount = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClusterJoinTokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TargetNodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TargetAdvertiseIp = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    FailureDomain = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConsumedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConsumedByNodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterJoinTokens", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClusterLeases",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OwnerNodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uuid", nullable: false),
                    AcquiredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterLeases", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "ClusterNodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    AdvertiseEndpoint = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    FailureDomain = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CapacityBytes = table.Column<long>(type: "bigint", nullable: false),
                    FreeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    JoinedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastHeartbeatUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterNodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClusterSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ClusterId = table.Column<Guid>(type: "uuid", nullable: false),
                    DesiredReplicationFactor = table.Column<int>(type: "integer", nullable: false),
                    MinWriteQuorum = table.Column<int>(type: "integer", nullable: false),
                    BackfillMaxBytesPerSecond = table.Column<long>(type: "bigint", nullable: false),
                    BackfillMaxConcurrency = table.Column<int>(type: "integer", nullable: false),
                    HeartbeatTimeoutSeconds = table.Column<int>(type: "integer", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DataProtectionKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FriendlyName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Xml = table.Column<string>(type: "text", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IntegrityScrubRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BlobsChecked = table.Column<int>(type: "integer", nullable: false),
                    IssuesFound = table.Column<int>(type: "integer", nullable: false),
                    BytesVerified = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ErrorMessage = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegrityScrubRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PendingBlobDeletions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    PhysicalPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    DeleteMetadataSidecar = table.Column<bool>(type: "boolean", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingBlobDeletions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    PasswordHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    IsSystemManaged = table.Column<bool>(type: "boolean", nullable: false),
                    SecurityStamp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FailedLoginAttempts = table.Column<int>(type: "integer", nullable: false),
                    LockoutEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastLoginUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ApiKeyBucketPermissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApiKeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Permission = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiKeyBucketPermissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApiKeyBucketPermissions_ApiKeys_ApiKeyId",
                        column: x => x.ApiKeyId,
                        principalTable: "ApiKeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ApiKeyBucketPermissions_Buckets_BucketId",
                        column: x => x.BucketId,
                        principalTable: "Buckets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MultipartUploads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentDisposition = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    CacheControl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    UserMetadataJson = table.Column<string>(type: "text", nullable: true),
                    SourceAccessKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MultipartUploads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MultipartUploads_Buckets_BucketId",
                        column: x => x.BucketId,
                        principalTable: "Buckets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ObjectFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentObjectFolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ShortName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    PathHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectFolders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObjectFolders_Buckets_BucketId",
                        column: x => x.BucketId,
                        principalTable: "Buckets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ObjectFolders_ObjectFolders_ParentObjectFolderId",
                        column: x => x.ParentObjectFolderId,
                        principalTable: "ObjectFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "IntegrityScrubIssues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ScrubRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObjectVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PhysicalPath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    ExpectedBlobHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActualBlobHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IssueType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Details = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    DetectedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ResolvedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegrityScrubIssues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IntegrityScrubIssues_IntegrityScrubRuns_ScrubRunId",
                        column: x => x.ScrubRunId,
                        principalTable: "IntegrityScrubRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MultipartUploadParts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MultipartUploadId = table.Column<Guid>(type: "uuid", nullable: false),
                    PartNumber = table.Column<int>(type: "integer", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Md5Hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    NodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PhysicalPath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    UploadedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MultipartUploadParts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MultipartUploadParts_MultipartUploads_MultipartUploadId",
                        column: x => x.MultipartUploadId,
                        principalTable: "MultipartUploads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ObjectTags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StoredObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectTags", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ObjectVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StoredObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceAccessKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    BlobHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Md5Hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ETag = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    IsEncrypted = table.Column<bool>(type: "boolean", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentDisposition = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    CacheControl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    UserMetadataJson = table.Column<string>(type: "text", nullable: true),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    PurgePendingUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ObjectVersionStorageLocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ObjectVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReplicaState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PhysicalPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    MetadataCheck = table.Column<bool>(type: "boolean", nullable: false),
                    LastVerifiedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectVersionStorageLocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObjectVersionStorageLocations_ObjectVersions_ObjectVersionId",
                        column: x => x.ObjectVersionId,
                        principalTable: "ObjectVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StoredObjects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BucketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentObjectFolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Key = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ShortName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CurrentVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsProtected = table.Column<bool>(type: "boolean", nullable: false),
                    LockMode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RetainUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProtectionChangedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProtectionChangedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ProtectionReason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoredObjects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StoredObjects_Buckets_BucketId",
                        column: x => x.BucketId,
                        principalTable: "Buckets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StoredObjects_ObjectFolders_ParentObjectFolderId",
                        column: x => x.ParentObjectFolderId,
                        principalTable: "ObjectFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_StoredObjects_ObjectVersions_CurrentVersionId",
                        column: x => x.CurrentVersionId,
                        principalTable: "ObjectVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeyBucketPermissions_ApiKeyId_BucketId",
                table: "ApiKeyBucketPermissions",
                columns: new[] { "ApiKeyId", "BucketId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeyBucketPermissions_BucketId",
                table: "ApiKeyBucketPermissions",
                column: "BucketId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_AccessKey",
                table: "ApiKeys",
                column: "AccessKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_IsSystemManaged",
                table: "ApiKeys",
                column: "IsSystemManaged");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_Action_OccurredUtc",
                table: "AuditLogs",
                columns: new[] { "Action", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_BucketId_OccurredUtc",
                table: "AuditLogs",
                columns: new[] { "BucketId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_CorrelationId",
                table: "AuditLogs",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_ObjectId_OccurredUtc",
                table: "AuditLogs",
                columns: new[] { "ObjectId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_OccurredUtc",
                table: "AuditLogs",
                column: "OccurredUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Buckets_Name",
                table: "Buckets",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CleanupFailures_ConsecutiveFailures",
                table: "CleanupFailures",
                column: "ConsecutiveFailures");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupFailures_Operation_ObjectId",
                table: "CleanupFailures",
                columns: new[] { "Operation", "ObjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRuns_StartedUtc",
                table: "CleanupRuns",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ClusterJoinTokens_ExpiresUtc",
                table: "ClusterJoinTokens",
                column: "ExpiresUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ClusterJoinTokens_TokenHash",
                table: "ClusterJoinTokens",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClusterLeases_ExpiresUtc",
                table: "ClusterLeases",
                column: "ExpiresUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ClusterNodes_NodeId",
                table: "ClusterNodes",
                column: "NodeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClusterNodes_Status_LastHeartbeatUtc",
                table: "ClusterNodes",
                columns: new[] { "Status", "LastHeartbeatUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DataProtectionKeys_FriendlyName",
                table: "DataProtectionKeys",
                column: "FriendlyName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IntegrityScrubIssues_DetectedUtc",
                table: "IntegrityScrubIssues",
                column: "DetectedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrityScrubIssues_ResolvedUtc",
                table: "IntegrityScrubIssues",
                column: "ResolvedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrityScrubIssues_ScrubRunId",
                table: "IntegrityScrubIssues",
                column: "ScrubRunId");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrityScrubRuns_StartedUtc",
                table: "IntegrityScrubRuns",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MultipartUploadParts_MultipartUploadId_PartNumber",
                table: "MultipartUploadParts",
                columns: new[] { "MultipartUploadId", "PartNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MultipartUploads_BucketId_CreatedUtc",
                table: "MultipartUploads",
                columns: new[] { "BucketId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MultipartUploads_ExpiresUtc",
                table: "MultipartUploads",
                column: "ExpiresUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectFolders_BucketId_Path",
                table: "ObjectFolders",
                columns: new[] { "BucketId", "Path" });

            migrationBuilder.CreateIndex(
                name: "IX_ObjectFolders_BucketId_PathHash",
                table: "ObjectFolders",
                columns: new[] { "BucketId", "PathHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObjectFolders_ParentObjectFolderId",
                table: "ObjectFolders",
                column: "ParentObjectFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectTags_StoredObjectId_Key_Value",
                table: "ObjectTags",
                columns: new[] { "StoredObjectId", "Key", "Value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersions_BlobHash",
                table: "ObjectVersions",
                column: "BlobHash");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersions_StoredObjectId_CreatedUtc",
                table: "ObjectVersions",
                columns: new[] { "StoredObjectId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_MetadataCheck",
                table: "ObjectVersionStorageLocations",
                column: "MetadataCheck");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_NodeId_ReplicaState",
                table: "ObjectVersionStorageLocations",
                columns: new[] { "NodeId", "ReplicaState" });

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId_NodeId",
                table: "ObjectVersionStorageLocations",
                columns: new[] { "ObjectVersionId", "NodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PendingBlobDeletions_NodeId_NextAttemptUtc",
                table: "PendingBlobDeletions",
                columns: new[] { "NodeId", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PendingBlobDeletions_NodeId_PhysicalPath",
                table: "PendingBlobDeletions",
                columns: new[] { "NodeId", "PhysicalPath" });

            migrationBuilder.CreateIndex(
                name: "IX_StoredObjects_BucketId_Key",
                table: "StoredObjects",
                columns: new[] { "BucketId", "Key" });

            migrationBuilder.CreateIndex(
                name: "IX_StoredObjects_BucketId_KeyHash",
                table: "StoredObjects",
                columns: new[] { "BucketId", "KeyHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StoredObjects_CurrentVersionId",
                table: "StoredObjects",
                column: "CurrentVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_StoredObjects_DeletedUtc",
                table: "StoredObjects",
                column: "DeletedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_StoredObjects_ParentObjectFolderId",
                table: "StoredObjects",
                column: "ParentObjectFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Username",
                table: "Users",
                column: "Username",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ObjectTags_StoredObjects_StoredObjectId",
                table: "ObjectTags",
                column: "StoredObjectId",
                principalTable: "StoredObjects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ObjectVersions_StoredObjects_StoredObjectId",
                table: "ObjectVersions",
                column: "StoredObjectId",
                principalTable: "StoredObjects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ObjectFolders_Buckets_BucketId",
                table: "ObjectFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_StoredObjects_Buckets_BucketId",
                table: "StoredObjects");

            migrationBuilder.DropForeignKey(
                name: "FK_ObjectVersions_StoredObjects_StoredObjectId",
                table: "ObjectVersions");

            migrationBuilder.DropTable(
                name: "ApiKeyBucketPermissions");

            migrationBuilder.DropTable(
                name: "AuditLogs");

            migrationBuilder.DropTable(
                name: "CleanupFailures");

            migrationBuilder.DropTable(
                name: "CleanupRuns");

            migrationBuilder.DropTable(
                name: "ClusterJoinTokens");

            migrationBuilder.DropTable(
                name: "ClusterLeases");

            migrationBuilder.DropTable(
                name: "ClusterNodes");

            migrationBuilder.DropTable(
                name: "ClusterSettings");

            migrationBuilder.DropTable(
                name: "DataProtectionKeys");

            migrationBuilder.DropTable(
                name: "IntegrityScrubIssues");

            migrationBuilder.DropTable(
                name: "MultipartUploadParts");

            migrationBuilder.DropTable(
                name: "ObjectTags");

            migrationBuilder.DropTable(
                name: "ObjectVersionStorageLocations");

            migrationBuilder.DropTable(
                name: "PendingBlobDeletions");

            migrationBuilder.DropTable(
                name: "Users");

            migrationBuilder.DropTable(
                name: "ApiKeys");

            migrationBuilder.DropTable(
                name: "IntegrityScrubRuns");

            migrationBuilder.DropTable(
                name: "MultipartUploads");

            migrationBuilder.DropTable(
                name: "Buckets");

            migrationBuilder.DropTable(
                name: "StoredObjects");

            migrationBuilder.DropTable(
                name: "ObjectFolders");

            migrationBuilder.DropTable(
                name: "ObjectVersions");
        }
    }
}
