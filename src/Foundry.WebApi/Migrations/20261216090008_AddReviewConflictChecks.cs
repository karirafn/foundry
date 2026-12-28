using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewConflictChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "review_conflict_checks",
                columns: table => new
                {
                    monitored_repository_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    issue_number = table.Column<int>(type: "INTEGER", nullable: false),
                    checked_pull_request_head_sha = table.Column<string>(type: "TEXT", nullable: false),
                    checked_default_head_sha = table.Column<string>(type: "TEXT", nullable: false),
                    outcome = table.Column<string>(type: "TEXT", nullable: false),
                    holds_slot = table.Column<bool>(type: "INTEGER", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_review_conflict_checks", x => new { x.monitored_repository_id, x.issue_number });
                    table.ForeignKey(
                        name: "FK_review_conflict_checks_monitored_repositories_monitored_repository_id",
                        column: x => x.monitored_repository_id,
                        principalTable: "monitored_repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_review_conflict_checks_slot_holder",
                table: "review_conflict_checks",
                column: "monitored_repository_id",
                unique: true,
                filter: "holds_slot = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "review_conflict_checks");
        }
    }
}
