using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddSuggestionStateChangeRun : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "worker_run_id",
                table: "suggestion_state_changes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_suggestion_state_changes_worker_run_id",
                table: "suggestion_state_changes",
                column: "worker_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_suggestion_sightings_worker_run_id",
                table: "suggestion_sightings",
                column: "worker_run_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_suggestion_state_changes_worker_run_id",
                table: "suggestion_state_changes");

            migrationBuilder.DropIndex(
                name: "IX_suggestion_sightings_worker_run_id",
                table: "suggestion_sightings");

            migrationBuilder.DropColumn(
                name: "worker_run_id",
                table: "suggestion_state_changes");
        }
    }
}
