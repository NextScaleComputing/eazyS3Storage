using System;
using EazyStorage.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    [DbContext(typeof(StorageDbContext))]
    [Migration("20260825000000_MoveClusterIdToRegistry")]
    public partial class MoveClusterIdToRegistry : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RegistrySettings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_RegistrySettings", x => x.Key));

            // Preserve the first valid legacy value. If no prior value exists, startup creates one.
            migrationBuilder.Sql("""
                INSERT INTO `RegistrySettings` (`Key`, `Value`)
                SELECT 'ClusterId', `ClusterId`
                FROM `ClusterMembers`
                WHERE `ClusterId` <> '00000000-0000-0000-0000-000000000000'
                LIMIT 1;
                """);

            migrationBuilder.DropColumn(
                name: "ClusterId",
                table: "ClusterMembers");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClusterId",
                table: "ClusterMembers",
                type: "char(36)",
                nullable: false,
                defaultValue: Guid.Empty);

            migrationBuilder.DropTable(name: "RegistrySettings");
        }
    }
}
