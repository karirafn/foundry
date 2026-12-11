using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddIssueStartedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "started_at",
                table: "issues",
                type: "TEXT",
                nullable: true);

            // An issue is started at its first claim of any run kind. One with no claim row in the log, which only
            // reaches back so far, has been claimed unless it is still unclaimed or finished without one, so its
            // detection time stands in for the claim it made before the log began.
            migrationBuilder.Sql(
                """
                UPDATE issues SET started_at = COALESCE(
                    (SELECT MIN(t.entered_at)
                     FROM issue_step_transitions t
                     WHERE t.issue_id = issues.id
                       AND t.state IN ('triage_in_progress', 'in_progress', 'revision_in_progress', 'review_in_progress')),
                    CASE
                        WHEN issues.state NOT IN ('completed', 'detected', 'triage_queued', 'triage_blocked')
                        THEN issues.detected_at
                    END);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "started_at",
                table: "issues");
        }
    }
}
