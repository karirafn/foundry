using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class DiscardFinishedReviewRunExcerpts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A finished review run's verdict was checked against its pipeline log excerpts before it ended, and
            // nothing reads them after (ADR 0143), so each excerpt job's log reads 'discarded' with no text, as a run
            // that ends from now on stores it.
            migrationBuilder.Sql(
                """
                UPDATE worker_runs
                SET supplied_review_facts = json_set(
                    supplied_review_facts,
                    '$.pipeline.jobs',
                    (SELECT json_group_array(
                        CASE WHEN json_extract(j.value, '$.log') = 'excerpt'
                             THEN json_set(j.value, '$.log', 'discarded', '$.excerpt', NULL)
                             ELSE json(j.value) END)
                     FROM json_each(supplied_review_facts, '$.pipeline.jobs') AS j))
                WHERE state IN ('completed', 'failed')
                  AND json_type(supplied_review_facts, '$.pipeline.jobs') = 'array';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The dropped excerpt text cannot be restored.
        }
    }
}
