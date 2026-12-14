using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddClusterMemberIsPrimary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsPrimary",
                table: "ClusterMembers",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_ClusterMembers_IsPrimary",
                table: "ClusterMembers",
                column: "IsPrimary",
                unique: true,
                filter: "`IsPrimary` = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ClusterMembers_IsPrimary",
                table: "ClusterMembers");

            migrationBuilder.DropColumn(
                name: "IsPrimary",
                table: "ClusterMembers");
        }
    }
}
