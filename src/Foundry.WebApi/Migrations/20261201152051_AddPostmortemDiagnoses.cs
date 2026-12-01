using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddPostmortemDiagnoses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "finished_issue",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supplied_postmortem_facts",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "diagnoses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    issue_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    worker_run_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    category = table.Column<string>(type: "TEXT", nullable: false),
                    summary = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    evidence = table.Column<string>(type: "TEXT", nullable: false),
                    friction = table.Column<string>(type: "TEXT", nullable: false),
                    diagnosed_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_diagnoses", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "pending_postmortems",
                columns: table => new
                {
                    transition_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    issue_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_postmortems", x => x.transition_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_diagnoses_issue_id",
                table: "diagnoses",
                column: "issue_id");

            migrationBuilder.CreateIndex(
                name: "IX_diagnoses_worker_run_id",
                table: "diagnoses",
                column: "worker_run_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pending_postmortems_requested_at",
                table: "pending_postmortems",
                column: "requested_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "diagnoses");

            migrationBuilder.DropTable(
                name: "pending_postmortems");

            migrationBuilder.DropColumn(
                name: "finished_issue",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "supplied_postmortem_facts",
                table: "worker_runs");
        }
    }
}
