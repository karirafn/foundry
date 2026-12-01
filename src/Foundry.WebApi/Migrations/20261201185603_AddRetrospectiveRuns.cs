using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddRetrospectiveRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "issue_id",
                table: "worker_runs",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "audit_id",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "subject_kind",
                table: "worker_runs",
                type: "TEXT",
                unicode: false,
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            // Every run so far had an issue: a postmortem read a finished one, every other role claimed its own.
            migrationBuilder.Sql(
                "UPDATE worker_runs SET subject_kind = CASE WHEN role = 'postmortem' THEN 'finished_issue' ELSE 'claimed_issue' END;");

            migrationBuilder.AddColumn<string>(
                name: "supplied_source",
                table: "worker_runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "files",
                table: "suggestions",
                type: "TEXT",
                nullable: false,
                defaultValueSql: "'[]'");

            migrationBuilder.AddColumn<Guid>(
                name: "revert_of",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "foundry_repository_id",
                table: "global_settings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "audits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    packet_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    input = table.Column<string>(type: "TEXT", nullable: false),
                    started_at = table.Column<string>(type: "TEXT", nullable: false),
                    worker_run_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    commit = table.Column<string>(type: "TEXT", nullable: true),
                    source_unavailable_reason = table.Column<string>(type: "TEXT", nullable: true),
                    ended_at = table.Column<string>(type: "TEXT", nullable: true),
                    result = table.Column<string>(type: "TEXT", nullable: true),
                    failure_category = table.Column<string>(type: "TEXT", nullable: true),
                    running = table.Column<int>(type: "INTEGER", nullable: true, computedColumnSql: "CASE WHEN ended_at IS NULL THEN 1 END"),
                    count_dropped = table.Column<int>(type: "INTEGER", nullable: true),
                    count_new = table.Column<int>(type: "INTEGER", nullable: true),
                    count_resighted = table.Column<int>(type: "INTEGER", nullable: true),
                    count_reverts = table.Column<int>(type: "INTEGER", nullable: true),
                    count_withdrawn = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "pending_retrospectives",
                columns: table => new
                {
                    audit_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_retrospectives", x => x.audit_id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_worker_runs_subject_issue_id",
                table: "worker_runs",
                sql: "(subject_kind = 'none' AND issue_id IS NULL) OR (subject_kind <> 'none' AND issue_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_audits_running",
                table: "audits",
                column: "running",
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_audits_started_at",
                table: "audits",
                column: "started_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audits");

            migrationBuilder.DropTable(
                name: "pending_retrospectives");

            migrationBuilder.DropCheckConstraint(
                name: "ck_worker_runs_subject_issue_id",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "audit_id",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "subject_kind",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "supplied_source",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "files",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "revert_of",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "foundry_repository_id",
                table: "global_settings");

            migrationBuilder.AlterColumn<Guid>(
                name: "issue_id",
                table: "worker_runs",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
