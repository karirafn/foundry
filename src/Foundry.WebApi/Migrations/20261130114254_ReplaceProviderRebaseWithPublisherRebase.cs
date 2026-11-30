using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceProviderRebaseWithPublisherRebase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pre_rebase_head_sha",
                table: "pending_rebases");

            migrationBuilder.AddColumn<int>(
                name: "stale_head_attempts",
                table: "pending_rebases",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // An episode waiting for a provider rebase restarts: the rebase step re-reads ancestry and, when the
            // branch is still behind, asks the Publisher.
            migrationBuilder.Sql(
                "UPDATE pending_rebases SET requested_at = NULL WHERE resolved_at IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "stale_head_attempts",
                table: "pending_rebases");

            migrationBuilder.AddColumn<string>(
                name: "pre_rebase_head_sha",
                table: "pending_rebases",
                type: "TEXT",
                unicode: false,
                maxLength: 64,
                nullable: true);
        }
    }
}
