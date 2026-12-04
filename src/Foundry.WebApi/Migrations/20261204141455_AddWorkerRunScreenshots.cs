using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkerRunScreenshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "listed_screenshots",
                table: "worker_runs",
                type: "TEXT",
                maxLength: 2147483647,
                nullable: true,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "screenshots",
                table: "worker_runs",
                type: "TEXT",
                maxLength: 2147483647,
                nullable: false,
                defaultValue: "[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "listed_screenshots",
                table: "worker_runs");

            migrationBuilder.DropColumn(
                name: "screenshots",
                table: "worker_runs");
        }
    }
}
