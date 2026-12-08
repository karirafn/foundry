using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddDispatchPauseIntervals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "intervals_recorded_since",
                table: "dispatch_pause",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            // Recording begins now: a pause already active has no interval, and readers treat earlier time as unknown.
            // strftime + offset suffix produces yyyy-MM-dd HH:mm:ss.fffffffzzz, the EF Core SQLite DateTimeOffset format.
            migrationBuilder.Sql(
                """
                UPDATE dispatch_pause
                SET intervals_recorded_since = strftime('%Y-%m-%d %H:%M:%S', 'now') || '.0000000+00:00';
                """);

            migrationBuilder.CreateTable(
                name: "dispatch_pause_intervals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    reason = table.Column<string>(type: "TEXT", unicode: false, maxLength: 20, nullable: false),
                    host = table.Column<string>(type: "TEXT", maxLength: 253, nullable: true),
                    started_at = table.Column<string>(type: "TEXT", nullable: false),
                    ended_at = table.Column<string>(type: "TEXT", nullable: true),
                    dispatch_pause_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dispatch_pause_intervals", x => x.id);
                    table.ForeignKey(
                        name: "FK_dispatch_pause_intervals_dispatch_pause_dispatch_pause_id",
                        column: x => x.dispatch_pause_id,
                        principalTable: "dispatch_pause",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_dispatch_pause_intervals_dispatch_pause_id",
                table: "dispatch_pause_intervals",
                column: "dispatch_pause_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_pause_intervals_ended_at",
                table: "dispatch_pause_intervals",
                column: "ended_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dispatch_pause_intervals");

            // A plain column drop: DropColumn would rebuild dispatch_pause from the previous target model.
            migrationBuilder.Sql("ALTER TABLE \"dispatch_pause\" DROP COLUMN \"intervals_recorded_since\";");
        }
    }
}
