using EazyStorage.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    [DbContext(typeof(StorageDbContext))]
    [Migration("20260824040000_ReplaceClusterMemberPrimaryIndex")]
    public partial class ReplaceClusterMemberPrimaryIndex : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ClusterMembers_IsPrimary",
                table: "ClusterMembers");

            migrationBuilder.AddColumn<int>(
                name: "PrimaryConstraint",
                table: "ClusterMembers",
                type: "int",
                nullable: true,
                computedColumnSql: "IF(`IsPrimary` = 1, 1, NULL)",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClusterMembers_PrimaryConstraint",
                table: "ClusterMembers",
                column: "PrimaryConstraint",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ClusterMembers_PrimaryConstraint",
                table: "ClusterMembers");

            migrationBuilder.DropColumn(
                name: "PrimaryConstraint",
                table: "ClusterMembers");

            migrationBuilder.CreateIndex(
                name: "IX_ClusterMembers_IsPrimary",
                table: "ClusterMembers",
                column: "IsPrimary",
                unique: true,
                filter: "`IsPrimary` = 1");
        }
    }
}
