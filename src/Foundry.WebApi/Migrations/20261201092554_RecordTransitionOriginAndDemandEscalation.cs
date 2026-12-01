using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class RecordTransitionOriginAndDemandEscalation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "demand_escalated_at",
                table: "issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "demand_escalation_cause",
                table: "issues",
                type: "TEXT",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "actor",
                table: "issue_step_transitions",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "worker_run_id",
                table: "issue_step_transitions",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "demand_escalated_at",
                table: "issues");

            migrationBuilder.DropColumn(
                name: "demand_escalation_cause",
                table: "issues");

            migrationBuilder.DropColumn(
                name: "actor",
                table: "issue_step_transitions");

            migrationBuilder.DropColumn(
                name: "worker_run_id",
                table: "issue_step_transitions");
        }
    }
}
