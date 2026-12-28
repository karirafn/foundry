using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddSuggestionVettingRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "suggestion_id",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supplied_evidence_ids",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_unavailable_reason",
                table: "worker_runs",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "vetting_id",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pending_vettings",
                columns: table => new
                {
                    suggestion_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    round = table.Column<int>(type: "INTEGER", nullable: false),
                    vetting_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    worker_run_id = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_vettings", x => new { x.suggestion_id, x.round });
                });

            migrationBuilder.CreateIndex(
                name: "IX_pending_vettings_worker_run_id",
                table: "pending_vettings",
                column: "worker_run_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_vettings");

            migrationBuilder.DropColumn(
                name: "suggestion_id",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "supplied_evidence_ids",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "target_unavailable_reason",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "vetting_id",
                table: "worker_runs");
        }
    }
}
