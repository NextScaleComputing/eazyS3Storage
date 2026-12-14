using System;
using EazyStorage.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    [DbContext(typeof(StorageDbContext))]
    [Migration("20260826000000_AddClusterMemberStatuses")]
    public partial class AddClusterMemberStatuses : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // MySQL DDL is not transactional. The previous failed attempt may
            // have already added this column before it reached CreateTable.
            migrationBuilder.Sql(
                "ALTER TABLE `ClusterMembers` ADD COLUMN IF NOT EXISTS `BaseUrl` varchar(2048) NULL;");

            migrationBuilder.CreateTable(
                name: "ClusterMemberStatuses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ObserverMemberId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TargetMemberId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    LastAttemptUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastSuccessfulFetchUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastError = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClusterMemberStatuses", x => x.Id);
                    table.ForeignKey("FK_ClusterMemberStatuses_ClusterMembers_ObserverMemberId", x => x.ObserverMemberId, "ClusterMembers", "Id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_ClusterMemberStatuses_ClusterMembers_TargetMemberId", x => x.TargetMemberId, "ClusterMembers", "Id", onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(name: "IX_ClusterMemberStatuses_ObserverMemberId_TargetMemberId", table: "ClusterMemberStatuses", columns: new[] { "ObserverMemberId", "TargetMemberId" }, unique: true);
            migrationBuilder.CreateIndex(name: "IX_ClusterMemberStatuses_TargetMemberId", table: "ClusterMemberStatuses", column: "TargetMemberId");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ClusterMemberStatuses");
            migrationBuilder.DropColumn(name: "BaseUrl", table: "ClusterMembers");
        }
    }
}