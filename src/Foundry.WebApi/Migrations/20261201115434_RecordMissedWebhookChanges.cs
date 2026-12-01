using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class RecordMissedWebhookChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "missed_webhook_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    monitored_repository_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    categories = table.Column<int>(type: "INTEGER", nullable: false),
                    detected_at = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_missed_webhook_changes", x => x.id);
                    table.ForeignKey(
                        name: "FK_missed_webhook_changes_monitored_repositories_monitored_repository_id",
                        column: x => x.monitored_repository_id,
                        principalTable: "monitored_repositories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_missed_webhook_changes_detected_at",
                table: "missed_webhook_changes",
                column: "detected_at");

            migrationBuilder.CreateIndex(
                name: "IX_missed_webhook_changes_monitored_repository_id",
                table: "missed_webhook_changes",
                column: "monitored_repository_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "missed_webhook_changes");
        }
    }
}
