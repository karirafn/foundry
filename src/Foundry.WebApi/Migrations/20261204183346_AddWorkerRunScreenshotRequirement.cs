using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkerRunScreenshotRequirement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "screenshot_requirement",
                table: "worker_runs",
                type: "TEXT",
                unicode: false,
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // DropColumn rebuilds worker_runs from AddWorkerRunScreenshots' target model, which lacks
            // supplied_postmortem_suggestions, so the rebuild would lose that column and break the next rollback step.
            migrationBuilder.Sql("ALTER TABLE \"worker_runs\" DROP COLUMN \"screenshot_requirement\";");
        }
    }
}
