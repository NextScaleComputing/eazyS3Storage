using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddObjectVersionMd5Hash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Md5Hash",
                table: "ObjectVersions",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Md5Hash",
                table: "ObjectVersions");
        }
    }
}
