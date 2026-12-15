using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddSuggestionVetting : Migration
    {
        private static readonly string[] VersionRoundIndexColumns = ["suggestion_id", "round"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "current_vetting_id",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "vetting_attempts",
                table: "suggestions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "vetting_failure_reason",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "suggestion_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    round = table.Column<int>(type: "INTEGER", nullable: false),
                    title = table.Column<string>(type: "TEXT", nullable: false),
                    summary = table.Column<string>(type: "TEXT", nullable: false),
                    change = table.Column<string>(type: "TEXT", nullable: false),
                    acceptance_criteria = table.Column<string>(type: "TEXT", nullable: false),
                    target_repository_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    vetter_reason = table.Column<string>(type: "TEXT", nullable: true),
                    vetting_run_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    suggestion_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_suggestion_versions", x => x.id);
                    table.ForeignKey(
                        name: "FK_suggestion_versions_suggestions_suggestion_id",
                        column: x => x.suggestion_id,
                        principalTable: "suggestions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_suggestion_versions_suggestion_id_round",
                table: "suggestion_versions",
                columns: VersionRoundIndexColumns,
                unique: true);

            // Each stored suggestion gets its intake text as round 0, copied from its own columns; no state moves.
            // Ids are uppercase, matching how EF Core writes a Guid, so a later update by id finds the row.
            migrationBuilder.Sql(
                """
                INSERT INTO suggestion_versions (id, suggestion_id, round, title, summary, change, acceptance_criteria,
                                                 target_repository_id, vetter_reason, vetting_run_id, created_at)
                SELECT upper(
                           hex(randomblob(4)) || '-' ||
                           hex(randomblob(2)) || '-' ||
                           '4' || substr(hex(randomblob(2)), 2) || '-' ||
                           substr('89AB', abs(random()) % 4 + 1, 1) ||
                           substr(hex(randomblob(2)), 2) || '-' ||
                           hex(randomblob(6))
                       ),
                       s.id, 0, s.title, s.summary, s.change, s.acceptance_criteria,
                       s.target_repository_id, NULL, NULL, s.created_at
                FROM suggestions AS s;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "suggestion_versions");

            migrationBuilder.DropColumn(
                name: "current_vetting_id",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "vetting_attempts",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "vetting_failure_reason",
                table: "suggestions");
        }
    }
}
