using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddSuggestionMeasurement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "after_window_end",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "after_window_start",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "merge_commit",
                table: "suggestions",
                type: "TEXT",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "merged_at",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "merged_pull_request_url",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "suggestion_measured_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    entry_id = table.Column<string>(type: "TEXT", nullable: false),
                    definition = table.Column<string>(type: "TEXT", nullable: false),
                    direction = table.Column<string>(type: "TEXT", nullable: false),
                    decides = table.Column<bool>(type: "INTEGER", nullable: false),
                    before_value = table.Column<decimal>(type: "TEXT", nullable: true),
                    before_denominator = table.Column<decimal>(type: "TEXT", nullable: true),
                    after_value = table.Column<decimal>(type: "TEXT", nullable: true),
                    after_denominator = table.Column<decimal>(type: "TEXT", nullable: true),
                    suggestion_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_suggestion_measured_entries", x => x.id);
                    table.ForeignKey(
                        name: "FK_suggestion_measured_entries_suggestions_suggestion_id",
                        column: x => x.suggestion_id,
                        principalTable: "suggestions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_suggestion_measured_entries_suggestion_id",
                table: "suggestion_measured_entries",
                column: "suggestion_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "suggestion_measured_entries");

            migrationBuilder.DropColumn(
                name: "after_window_end",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "after_window_start",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "merge_commit",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "merged_at",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "merged_pull_request_url",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "outcome",
                table: "suggestions");
        }
    }
}
