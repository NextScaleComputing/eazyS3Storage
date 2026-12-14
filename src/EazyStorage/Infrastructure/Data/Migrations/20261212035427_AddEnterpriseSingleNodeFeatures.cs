using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEnterpriseSingleNodeFeatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LockMode",
                table: "StoredObjects",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "RetainUntilUtc",
                table: "StoredObjects",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ETag",
                table: "ObjectVersions",
                type: "varchar(128)",
                maxLength: 128,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IsEncrypted",
                table: "ObjectVersions",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CorsRulesJson",
                table: "Buckets",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "MaxOlderVersionsOverride",
                table: "Buckets",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxRecentVersionsOverride",
                table: "Buckets",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ObjectExpirationDays",
                table: "Buckets",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecycleRetentionDaysOverride",
                table: "Buckets",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UsedBytes",
                table: "Buckets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "IntegrityScrubRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    StartedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    BlobsChecked = table.Column<int>(type: "int", nullable: false),
                    IssuesFound = table.Column<int>(type: "int", nullable: false),
                    BytesVerified = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ErrorMessage = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegrityScrubRuns", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "MultipartUploads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BucketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Key = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ContentType = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ContentDisposition = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CacheControl = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UserMetadataJson = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceAccessKey = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "IntegrityScrubIssues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ScrubRunId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BucketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ObjectVersionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PhysicalPath = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ExpectedBlobHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActualBlobHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IssueType = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Details = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DetectedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ResolvedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "MultipartUploadParts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    MultipartUploadId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PartNumber = table.Column<int>(type: "int", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Md5Hash = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PhysicalPath = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UploadedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IntegrityScrubIssues");

            migrationBuilder.DropTable(
                name: "MultipartUploadParts");

            migrationBuilder.DropTable(
                name: "IntegrityScrubRuns");

            migrationBuilder.DropTable(
                name: "MultipartUploads");

            migrationBuilder.DropColumn(
                name: "LockMode",
                table: "StoredObjects");

            migrationBuilder.DropColumn(
                name: "RetainUntilUtc",
                table: "StoredObjects");

            migrationBuilder.DropColumn(
                name: "ETag",
                table: "ObjectVersions");

            migrationBuilder.DropColumn(
                name: "IsEncrypted",
                table: "ObjectVersions");

            migrationBuilder.DropColumn(
                name: "CorsRulesJson",
                table: "Buckets");

            migrationBuilder.DropColumn(
                name: "MaxOlderVersionsOverride",
                table: "Buckets");

            migrationBuilder.DropColumn(
                name: "MaxRecentVersionsOverride",
                table: "Buckets");

            migrationBuilder.DropColumn(
                name: "ObjectExpirationDays",
                table: "Buckets");

            migrationBuilder.DropColumn(
                name: "RecycleRetentionDaysOverride",
                table: "Buckets");

            migrationBuilder.DropColumn(
                name: "UsedBytes",
                table: "Buckets");
        }
    }
}
