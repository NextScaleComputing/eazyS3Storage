using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveClusterSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Refuse ambiguous paths before changing persistent data or schema.
            migrationBuilder.Sql("""
                CREATE TEMPORARY TABLE `SingleNodeStoragePaths` AS
                    SELECT `ObjectVersionId`, `PhysicalPath`
                    FROM `ObjectVersionStorageLocations` WHERE 1 = 0;
                ALTER TABLE `SingleNodeStoragePaths` ADD PRIMARY KEY (`ObjectVersionId`);
                INSERT INTO `SingleNodeStoragePaths` (`ObjectVersionId`, `PhysicalPath`)
                    SELECT DISTINCT `ObjectVersionId`, REPLACE(`PhysicalPath`, CHAR(92), '/')
                    FROM `ObjectVersionStorageLocations`;
                DROP TEMPORARY TABLE `SingleNodeStoragePaths`;

                DELETE redundant FROM `ObjectVersionStorageLocations` AS redundant
                INNER JOIN `ObjectVersionStorageLocations` AS retained
                    ON redundant.`ObjectVersionId` = retained.`ObjectVersionId`
                    AND redundant.`Id` > retained.`Id`;
                UPDATE `ObjectVersionStorageLocations` SET `MetadataCheck` = 0;
                """);

            // Keep the ObjectVersion FK indexed while replacing the member index.
            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId",
                table: "ObjectVersionStorageLocations",
                column: "ObjectVersionId",
                unique: true);

            migrationBuilder.DropForeignKey(
                name: "FK_ObjectVersionStorageLocations_ClusterMembers_ClusterMemberId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropTable(
                name: "ClusterMemberStatuses");

            migrationBuilder.DropTable(
                name: "RegistrySettings");

            migrationBuilder.DropTable(
                name: "ClusterMembers");

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersionStorageLocations_ClusterMemberId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId_ClusterMemberId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "ClusterMemberId",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "IsAvailable",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "LastVerifiedUtc",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "NodeId",
                table: "AuditLogs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore the pre-upgrade database backup to recover membership and replica metadata.");
        }
    }
}
