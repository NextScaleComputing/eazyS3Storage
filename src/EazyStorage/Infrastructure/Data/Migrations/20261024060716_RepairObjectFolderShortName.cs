using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class RepairObjectFolderShortName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The legacy folder-short-name migration lacks discovery metadata; some databases already have the column.
            migrationBuilder.Sql("ALTER TABLE `ObjectFolders` ADD COLUMN IF NOT EXISTS `ShortName` varchar(255) CHARACTER SET utf8mb4 NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Preserve existing short names because the column may predate this repair.
        }
    }
}
