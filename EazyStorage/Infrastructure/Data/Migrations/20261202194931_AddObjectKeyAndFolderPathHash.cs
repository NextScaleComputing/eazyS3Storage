using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddObjectKeyAndFolderPathHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE `StoredObjects` ADD COLUMN IF NOT EXISTS `KeyHash` varchar(64) CHARACTER SET utf8mb4 NULL;");
            migrationBuilder.Sql("ALTER TABLE `ObjectFolders` ADD COLUMN IF NOT EXISTS `PathHash` varchar(64) CHARACTER SET utf8mb4 NULL;");
            migrationBuilder.Sql("CREATE UNIQUE INDEX IF NOT EXISTS `IX_StoredObjects_BucketId_KeyHash` ON `StoredObjects` (`BucketId`, `KeyHash`);");
            migrationBuilder.Sql("CREATE UNIQUE INDEX IF NOT EXISTS `IX_ObjectFolders_BucketId_PathHash` ON `ObjectFolders` (`BucketId`, `PathHash`);");
            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_StoredObjects_BucketId_Key` ON `StoredObjects`;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_ObjectFolders_BucketId_Path` ON `ObjectFolders`;");
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS `IX_StoredObjects_BucketId_Key` ON `StoredObjects` (`BucketId`, `Key`(255));");
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS `IX_ObjectFolders_BucketId_Path` ON `ObjectFolders` (`BucketId`, `Path`(255));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_StoredObjects_BucketId_Key` ON `StoredObjects`;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_ObjectFolders_BucketId_Path` ON `ObjectFolders`;");
            migrationBuilder.Sql("CREATE UNIQUE INDEX IF NOT EXISTS `IX_StoredObjects_BucketId_Key` ON `StoredObjects` (`BucketId`, `Key`);");
            migrationBuilder.Sql("CREATE UNIQUE INDEX IF NOT EXISTS `IX_ObjectFolders_BucketId_Path` ON `ObjectFolders` (`BucketId`, `Path`);");
            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_StoredObjects_BucketId_KeyHash` ON `StoredObjects`;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_ObjectFolders_BucketId_PathHash` ON `ObjectFolders`;");
            migrationBuilder.Sql("ALTER TABLE `StoredObjects` DROP COLUMN IF EXISTS `KeyHash`;");
            migrationBuilder.Sql("ALTER TABLE `ObjectFolders` DROP COLUMN IF EXISTS `PathHash`;");
        }
    }
}
