using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkerRunPhaseDurations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "dependency_scan_ms",
                table: "worker_runs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "prepare_ms",
                table: "worker_runs",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A plain column drop: DropColumn would rebuild worker_runs from the previous target model.
            migrationBuilder.Sql("ALTER TABLE \"worker_runs\" DROP COLUMN \"dependency_scan_ms\";");
            migrationBuilder.Sql("ALTER TABLE \"worker_runs\" DROP COLUMN \"prepare_ms\";");
        }
    }
}
