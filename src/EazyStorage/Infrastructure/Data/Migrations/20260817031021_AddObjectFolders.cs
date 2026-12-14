using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddObjectFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ParentObjectFolderId",
                table: "StoredObjects",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateTable(
                name: "ObjectFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BucketId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ParentObjectFolderId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Path = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObjectFolders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObjectFolders_Buckets_BucketId",
                        column: x => x.BucketId,
                        principalTable: "Buckets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ObjectFolders_ObjectFolders_ParentObjectFolderId",
                        column: x => x.ParentObjectFolderId,
                        principalTable: "ObjectFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_StoredObjects_ParentObjectFolderId",
                table: "StoredObjects",
                column: "ParentObjectFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_ObjectFolders_BucketId_Path",
                table: "ObjectFolders",
                columns: new[] { "BucketId", "Path" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObjectFolders_ParentObjectFolderId",
                table: "ObjectFolders",
                column: "ParentObjectFolderId");

            migrationBuilder.Sql(@"
CREATE PROCEDURE BackfillObjectFolders()
BEGIN
    DECLARE finished BOOLEAN DEFAULT FALSE;
    DECLARE objectBucketId CHAR(36);
    DECLARE objectKey VARCHAR(1024);
    DECLARE remainingKey VARCHAR(1024);
    DECLARE folderPath VARCHAR(1024);
    DECLARE folderName VARCHAR(255);
    DECLARE parentFolderId CHAR(36);
    DECLARE currentFolderId CHAR(36);
    DECLARE objectCursor CURSOR FOR
        SELECT DISTINCT BucketId, `Key` FROM StoredObjects WHERE LOCATE('/', `Key`) > 0;
    DECLARE CONTINUE HANDLER FOR NOT FOUND SET finished = TRUE;

    OPEN objectCursor;

    objectLoop: LOOP
        FETCH objectCursor INTO objectBucketId, objectKey;
        IF finished THEN
            LEAVE objectLoop;
        END IF;

        SET remainingKey = objectKey;
        SET folderPath = '';
        SET parentFolderId = NULL;

        folderLoop: WHILE LOCATE('/', remainingKey) > 0 DO
            SET folderName = SUBSTRING_INDEX(remainingKey, '/', 1);
            SET folderPath = IF(folderPath = '', folderName, CONCAT(folderPath, '/', folderName));

            INSERT IGNORE INTO ObjectFolders (Id, BucketId, ParentObjectFolderId, Name, Path)
            VALUES (UUID(), objectBucketId, parentFolderId, folderName, folderPath);

            SELECT Id INTO currentFolderId
            FROM ObjectFolders
            WHERE BucketId = objectBucketId AND Path = folderPath;

            SET parentFolderId = currentFolderId;
            SET remainingKey = SUBSTRING(remainingKey, LOCATE('/', remainingKey) + 1);
        END WHILE;

        UPDATE StoredObjects
        SET ParentObjectFolderId = parentFolderId
        WHERE BucketId = objectBucketId AND `Key` = objectKey;
    END LOOP;

    CLOSE objectCursor;
END;
");

            migrationBuilder.Sql("CALL BackfillObjectFolders();");
            migrationBuilder.Sql("DROP PROCEDURE BackfillObjectFolders;");

            migrationBuilder.AddForeignKey(
                name: "FK_StoredObjects_ObjectFolders_ParentObjectFolderId",
                table: "StoredObjects",
                column: "ParentObjectFolderId",
                principalTable: "ObjectFolders",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StoredObjects_ObjectFolders_ParentObjectFolderId",
                table: "StoredObjects");

            migrationBuilder.DropTable(
                name: "ObjectFolders");

            migrationBuilder.DropIndex(
                name: "IX_StoredObjects_ParentObjectFolderId",
                table: "StoredObjects");

            migrationBuilder.DropColumn(
                name: "ParentObjectFolderId",
                table: "StoredObjects");
        }
    }
}
