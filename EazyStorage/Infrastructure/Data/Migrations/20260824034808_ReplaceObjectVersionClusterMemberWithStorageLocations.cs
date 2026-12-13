using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceObjectVersionClusterMemberWithStorageLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ObjectVersions_ClusterMembers_ClusterMemberId",
                table: "ObjectVersions");

            migrationBuilder.DropIndex(
                name: "IX_ObjectVersions_ClusterMemberId",
                table: "ObjectVersions");

            migrationBuilder.CreateTable(
                name: "ObjectVersionStorageLocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ObjectVersionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ClusterMemberId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PhysicalPath = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectVersionStorageLocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObjectVersionStorageLocations_ClusterMembers_ClusterMemberId",
                        column: x => x.ClusterMemberId,
                        principalTable: "ClusterMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ObjectVersionStorageLocations_ObjectVersions_ObjectVersionId",
                        column: x => x.ObjectVersionId,
                        principalTable: "ObjectVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_ClusterMemberId",
                table: "ObjectVersionStorageLocations",
                column: "ClusterMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_ObjectVersionId_ClusterMemberId",
                table: "ObjectVersionStorageLocations",
                columns: new[] { "ObjectVersionId", "ClusterMemberId" },
                unique: true);

            migrationBuilder.Sql("""
                INSERT INTO ObjectVersionStorageLocations (Id, ObjectVersionId, ClusterMemberId, PhysicalPath, CreatedUtc)
                SELECT UUID(), Id, ClusterMemberId, PhysicalPath, CreatedUtc
                FROM ObjectVersions
                WHERE ClusterMemberId IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "ClusterMemberId",
                table: "ObjectVersions");

            migrationBuilder.DropColumn(
                name: "PhysicalPath",
                table: "ObjectVersions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ObjectVersionStorageLocations");

            migrationBuilder.AddColumn<Guid>(
                name: "ClusterMemberId",
                table: "ObjectVersions",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "PhysicalPath",
                table: "ObjectVersions",
                type: "varchar(2048)",
                maxLength: 2048,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersions_ClusterMemberId",
                table: "ObjectVersions",
                column: "ClusterMemberId");

            migrationBuilder.AddForeignKey(
                name: "FK_ObjectVersions_ClusterMembers_ClusterMemberId",
                table: "ObjectVersions",
                column: "ClusterMemberId",
                principalTable: "ClusterMembers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
