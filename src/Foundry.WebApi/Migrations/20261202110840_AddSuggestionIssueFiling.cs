using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddSuggestionIssueFiling : Migration
    {
        private static readonly string[] FiledIssueIndexColumns = ["filing_repository_id", "filed_issue_number"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "filed_issue_number",
                table: "suggestions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "filed_issue_url",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "filing_failure_reason",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "filing_repository_id",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "filing_requested_at",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "filing_status",
                table: "suggestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "pull_request_merged",
                table: "issues",
                type: "INTEGER",
                nullable: true,
                // Completed rows stored before the flag existed read as not merged rather than failing to load.
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_suggestions_filing_repository_id_filed_issue_number",
                table: "suggestions",
                columns: FiledIssueIndexColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_suggestions_filing_repository_id_filed_issue_number",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "filed_issue_number",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "filed_issue_url",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "filing_failure_reason",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "filing_repository_id",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "filing_requested_at",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "filing_status",
                table: "suggestions");

            migrationBuilder.DropColumn(
                name: "pull_request_merged",
                table: "issues");
        }
    }
}
