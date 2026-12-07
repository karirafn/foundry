using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "audits",
                type: "TEXT",
                nullable: false,
                defaultValue: "requested");

            migrationBuilder.AddColumn<string>(
                name: "claimed_at",
                table: "audits",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "run_started_at",
                table: "audits",
                type: "TEXT",
                nullable: true);

            // An audit recorded before claims were has no claim time: one with a run had started it.
            migrationBuilder.Sql(
                """
                UPDATE audits SET status = CASE
                    WHEN result = 'completed' THEN 'completed'
                    WHEN result = 'failed' THEN 'failed'
                    WHEN ended_at IS NULL AND worker_run_id IS NULL THEN 'requested'
                    ELSE 'running'
                END;
                """);

            migrationBuilder.DropColumn(
                name: "result",
                table: "audits");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "result",
                table: "audits",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE audits SET result = CASE
                    WHEN status = 'completed' THEN 'completed'
                    WHEN status = 'failed' THEN 'failed'
                    ELSE NULL
                END;
                """);

            migrationBuilder.DropColumn(
                name: "status",
                table: "audits");

            migrationBuilder.DropColumn(
                name: "claimed_at",
                table: "audits");

            migrationBuilder.DropColumn(
                name: "run_started_at",
                table: "audits");
        }
    }
}
