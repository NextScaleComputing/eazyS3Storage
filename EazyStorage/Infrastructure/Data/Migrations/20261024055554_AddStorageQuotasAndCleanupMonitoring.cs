using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageQuotasAndCleanupMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PurgePendingUtc",
                table: "ObjectVersions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "QuotaBytes",
                table: "Buckets",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CleanupFailures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Operation = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BucketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ObjectId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FirstFailedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastFailedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupFailures", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "CleanupRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    StartedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PurgedObjects = table.Column<int>(type: "int", nullable: false),
                    PrunedVersions = table.Column<int>(type: "int", nullable: false),
                    ReclaimedBytes = table.Column<long>(type: "bigint", nullable: false),
                    FailureCount = table.Column<int>(type: "int", nullable: false),
                    Error = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRuns", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CleanupFailures");

            migrationBuilder.DropTable(
                name: "CleanupRuns");

            migrationBuilder.DropColumn(
                name: "PurgePendingUtc",
                table: "ObjectVersions");

            migrationBuilder.DropColumn(
                name: "QuotaBytes",
                table: "Buckets");
        }
    }
}
