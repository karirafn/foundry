using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddPendingRestores : Migration
    {
        private static readonly string[] OnePendingPerIssueColumns = ["monitored_repository_id", "issue_number"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pending_restores",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    monitored_repository_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    issue_number = table.Column<int>(type: "INTEGER", nullable: false),
                    branch_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    expected_head = table.Column<string>(type: "TEXT", unicode: false, maxLength: 64, nullable: false),
                    files = table.Column<string>(type: "TEXT", maxLength: 2147483647, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    outcome = table.Column<string>(type: "TEXT", maxLength: 2147483647, nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_restores", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pending_restores_one_pending_per_issue",
                table: "pending_restores",
                columns: OnePendingPerIssueColumns,
                unique: true,
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_pending_restores_status",
                table: "pending_restores",
                column: "status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_restores");
        }
    }
}
