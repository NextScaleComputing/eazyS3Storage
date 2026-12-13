using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveApiKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ObjectVersions_ApiKeys_SourceApiKeyId",
                table: "ObjectVersions");

            migrationBuilder.DropTable(
                name: "ApiKeys");

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersions_SourceApiKeyId",
                table: "ObjectVersions");

            migrationBuilder.DropColumn(
                name: "SourceApiKeyId",
                table: "ObjectVersions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceApiKeyId",
                table: "ObjectVersions",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateTable(
                name: "ApiKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BucketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AccessKey = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AllowEdit = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SecretCiphertext = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SecretHash = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiKeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApiKeys_Buckets_BucketId",
                        column: x => x.BucketId,
                        principalTable: "Buckets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersions_SourceApiKeyId",
                table: "ObjectVersions",
                column: "SourceApiKeyId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_AccessKey",
                table: "ApiKeys",
                column: "AccessKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_BucketId",
                table: "ApiKeys",
                column: "BucketId");

            migrationBuilder.AddForeignKey(
                name: "FK_ObjectVersions_ApiKeys_SourceApiKeyId",
                table: "ObjectVersions",
                column: "SourceApiKeyId",
                principalTable: "ApiKeys",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
