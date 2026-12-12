using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddMetricSnapshots : Migration
    {
        private static readonly string[] SnapshotEntryIndexColumns = ["bucket_kind", "entry_id", "bucket_start"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "metric_observations",
                columns: table => new
                {
                    entry_id = table.Column<string>(type: "TEXT", nullable: false),
                    observed_at = table.Column<string>(type: "TEXT", nullable: false),
                    key = table.Column<string>(type: "TEXT", nullable: false),
                    value = table.Column<decimal>(type: "TEXT", nullable: true),
                    denominator = table.Column<decimal>(type: "TEXT", nullable: true),
                    unknown_count = table.Column<int>(type: "INTEGER", nullable: true),
                    no_data = table.Column<bool>(type: "INTEGER", nullable: false),
                    direction = table.Column<string>(type: "TEXT", nullable: false),
                    definition = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_metric_observations", x => new { x.entry_id, x.observed_at });
                });

            migrationBuilder.CreateTable(
                name: "metric_snapshots",
                columns: table => new
                {
                    bucket_kind = table.Column<string>(type: "TEXT", nullable: false),
                    bucket_start = table.Column<string>(type: "TEXT", nullable: false),
                    entry_id = table.Column<string>(type: "TEXT", nullable: false),
                    key = table.Column<string>(type: "TEXT", nullable: false),
                    repository_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    value = table.Column<decimal>(type: "TEXT", nullable: true),
                    denominator = table.Column<decimal>(type: "TEXT", nullable: true),
                    unknown_count = table.Column<int>(type: "INTEGER", nullable: true),
                    no_data = table.Column<bool>(type: "INTEGER", nullable: false),
                    direction = table.Column<string>(type: "TEXT", nullable: false),
                    definition = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_metric_snapshots", x => new { x.bucket_kind, x.bucket_start, x.entry_id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_metric_observations_observed_at",
                table: "metric_observations",
                column: "observed_at");

            migrationBuilder.CreateIndex(
                name: "IX_metric_snapshots_bucket_kind_entry_id_bucket_start",
                table: "metric_snapshots",
                columns: SnapshotEntryIndexColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "metric_observations");

            migrationBuilder.DropTable(
                name: "metric_snapshots");
        }
    }
}
