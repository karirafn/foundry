using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddPostmortems : Migration
    {
        private static readonly string[] IssueFinishedIndexColumns = ["issue_id", "finished_at"];

        // A random version-4 GUID in the uppercase text form EF Core stores a Guid in.
        private const string NewGuidSql =
            "upper(hex(randomblob(4))) || '-' || upper(hex(randomblob(2))) || '-4' || substr(upper(hex(randomblob(2))), 2) || '-' "
            + "|| substr('89AB', 1 + (abs(random()) % 4), 1) || substr(upper(hex(randomblob(2))), 2) || '-' || upper(hex(randomblob(6)))";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "postmortems",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    issue_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    transition_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    finished_at = table.Column<string>(type: "TEXT", nullable: false),
                    worker_run_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    skipped_reason = table.Column<string>(type: "TEXT", nullable: true),
                    failure_category = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_postmortems", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_postmortems_issue_id_finished_at",
                table: "postmortems",
                columns: IssueFinishedIndexColumns);

            migrationBuilder.CreateIndex(
                name: "IX_postmortems_transition_id",
                table: "postmortems",
                column: "transition_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_postmortems_worker_run_id",
                table: "postmortems",
                column: "worker_run_id");

            // Every issue that finished before postmortems were recorded gets one record, keyed by the time it entered its
            // current state. An issue with a diagnosis had its postmortem; every other completed issue is "untracked",
            // which states only that no record exists, since the past value of the Self-improvement switch is not stored.
            migrationBuilder.Sql(
                $"""
                INSERT INTO postmortems (id, issue_id, transition_id, finished_at, worker_run_id, status, skipped_reason, failure_category)
                SELECT {NewGuidSql}, i.id, NULL, i.entered_state_at, NULL, 'completed', NULL, NULL
                FROM issues i
                WHERE EXISTS (SELECT 1 FROM diagnoses d WHERE upper(d.issue_id) = upper(i.id));
                """);

            migrationBuilder.Sql(
                $"""
                INSERT INTO postmortems (id, issue_id, transition_id, finished_at, worker_run_id, status, skipped_reason, failure_category)
                SELECT {NewGuidSql}, i.id, NULL, i.entered_state_at, NULL, 'skipped', 'untracked', NULL
                FROM issues i
                WHERE i.state = 'completed'
                    AND NOT EXISTS (SELECT 1 FROM diagnoses d WHERE upper(d.issue_id) = upper(i.id));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "postmortems");
        }
    }
}
