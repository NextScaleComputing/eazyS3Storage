using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddObjectVersionStorageLocationMetadataCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MetadataCheck",
                table: "ObjectVersionStorageLocations",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_ObjectVersionStorageLocations_MetadataCheck",
                table: "ObjectVersionStorageLocations",
                column: "MetadataCheck");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ObjectVersionStorageLocations_MetadataCheck",
                table: "ObjectVersionStorageLocations");

            migrationBuilder.DropColumn(
                name: "MetadataCheck",
                table: "ObjectVersionStorageLocations");
        }
    }
}
