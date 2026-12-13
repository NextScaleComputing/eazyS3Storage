using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSymmetricClusterSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastVerifiedUtc",
                table: "ObjectVersionStorageLocations",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NodeId",
                table: "ObjectVersionStorageLocations",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "node-1")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReplicaState",
                table: "ObjectVersionStorageLocations",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Committed")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "NodeId",
                table: "MultipartUploadParts",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "node-1")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "NodeId",
                table: "IntegrityScrubRuns",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "node-1")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "NodeId",
                table: "IntegrityScrubIssues",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "node-1")
                .Annotation("MySql:CharSet", "utf8mb4");

            // Backfill legacy single-node rows before swapping the ObjectVersionId index.
            migrationBuilder.Sql("""
                UPDATE `ObjectVersionStorageLocations`
                SET `NodeId` = 'node-1'
                WHERE `NodeId` = '';

                UPDATE `ObjectVersionStorageLocations`
                SET `ReplicaState` = 'Committed'
                WHERE `ReplicaState` = '';

                UPDATE `MultipartUploadParts`
                SET `NodeId` = 'node-1'
                WHERE `NodeId` = '';

                UPDATE `IntegrityScrubRuns`
                SET `NodeId` = 'node-1'
                WHERE `NodeId` = '';

                UPDATE `IntegrityScrubIssues`
                SET `NodeId` = 'node-1'
                WHERE `NodeId` = '';
                """);

            // Create the composite (ObjectVersionId, NodeId) index BEFORE dropping the legacy
            // ObjectVersionId-only index so MariaDB keeps FK_ObjectVersionStorageLocations_ObjectVersions_ObjectVersionId satisfied.
            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId_NodeId",
                table: "ObjectVersionStorageLocations",
                columns: new[] { "ObjectVersionId", "NodeId" },
                unique: true);

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_NodeId_ReplicaState",
                table: "ObjectVersionStorageLocations",
                columns: new[] { "NodeId", "ReplicaState" });

            migrationBuilder.CreateTable(
                name: "ClusterJoinTokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TokenHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TargetNodeId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TargetAdvertiseIp = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FailureDomain = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedBy = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ConsumedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ConsumedByNodeId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterJoinTokens", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ClusterLeases",
                columns: table => new
                {
                    Name = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OwnerNodeId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LeaseToken = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AcquiredUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterLeases", x => x.Name);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ClusterNodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    NodeId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    InstanceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AdvertiseEndpoint = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FailureDomain = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CapacityBytes = table.Column<long>(type: "bigint", nullable: false),
                    FreeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    JoinedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastHeartbeatUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterNodes", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ClusterSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ClusterId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    DesiredReplicationFactor = table.Column<int>(type: "int", nullable: false),
                    MinWriteQuorum = table.Column<int>(type: "int", nullable: false),
                    BackfillMaxBytesPerSecond = table.Column<long>(type: "bigint", nullable: false),
                    BackfillMaxConcurrency = table.Column<int>(type: "int", nullable: false),
                    HeartbeatTimeoutSeconds = table.Column<int>(type: "int", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterSettings", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "DataProtectionKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FriendlyName = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Xml = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKeys", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "PendingBlobDeletions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    NodeId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BucketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PhysicalPath = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeleteMetadataSidecar = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingBlobDeletions", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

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
                name: "IX_PendingBlobDeletions_NodeId_NextAttemptUtc",
                table: "PendingBlobDeletions",
                columns: new[] { "NodeId", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PendingBlobDeletions_NodeId_PhysicalPath",
                table: "PendingBlobDeletions",
                columns: new[] { "NodeId", "PhysicalPath" })
                .Annotation("MySql:IndexPrefixLength", new[] { 0, 255 });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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
                name: "PendingBlobDeletions");

            // Recreate the single-column ObjectVersionId index BEFORE dropping the composite index
            // so MariaDB keeps FK_ObjectVersionStorageLocations_ObjectVersions_ObjectVersionId satisfied.
            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId",
                table: "ObjectVersionStorageLocations",
                column: "ObjectVersionId",
                unique: true);

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersionStorageLocations_NodeId_ReplicaState",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId_NodeId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "LastVerifiedUtc",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "NodeId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "ReplicaState",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "NodeId",
                table: "MultipartUploadParts");

            migrationBuilder.DropColumn(
                name: "NodeId",
                table: "IntegrityScrubRuns");

            migrationBuilder.DropColumn(
                name: "NodeId",
                table: "IntegrityScrubIssues");
        }
    }
}
