using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddChecksRuns : Migration
    {
        private static readonly string[] RepositoryCommitColumns = ["monitored_repository_id", "head_commit"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "checks_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    monitored_repository_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    issue_number = table.Column<int>(type: "INTEGER", nullable: false),
                    branch_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    head_commit = table.Column<string>(type: "TEXT", unicode: false, maxLength: 64, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    automatic_retry_available = table.Column<bool>(type: "INTEGER", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    source_token_hash = table.Column<string>(type: "TEXT", unicode: false, maxLength: 64, nullable: true),
                    result = table.Column<string>(type: "TEXT", maxLength: 2147483647, nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    log_tail = table.Column<string>(type: "TEXT", maxLength: 2147483647, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checks_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_checks_runs_repository_commit",
                table: "checks_runs",
                columns: RepositoryCommitColumns,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_checks_runs_source_token_hash",
                table: "checks_runs",
                column: "source_token_hash");

            migrationBuilder.CreateIndex(
                name: "ix_checks_runs_status",
                table: "checks_runs",
                column: "status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "checks_runs");
        }
    }
}
