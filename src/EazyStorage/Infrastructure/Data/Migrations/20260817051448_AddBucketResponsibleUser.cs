using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EazyStorage.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBucketResponsibleUser : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleUserId",
                table: "Buckets",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateIndex(
                name: "IX_Buckets_ResponsibleUserId",
                table: "Buckets",
                column: "ResponsibleUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Buckets_Users_ResponsibleUserId",
                table: "Buckets",
                column: "ResponsibleUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Buckets_Users_ResponsibleUserId",
                table: "Buckets");

            migrationBuilder.DropIndex(
                name: "IX_Buckets_ResponsibleUserId",
                table: "Buckets");

            migrationBuilder.DropColumn(
                name: "ResponsibleUserId",
                table: "Buckets");
        }
    }
}
