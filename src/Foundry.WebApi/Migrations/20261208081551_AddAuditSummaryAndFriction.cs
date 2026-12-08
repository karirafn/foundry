using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditSummaryAndFriction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "failed_during",
                table: "audits",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "friction",
                table: "audits",
                type: "TEXT",
                nullable: false,
                defaultValueSql: "'[]'");

            migrationBuilder.AddColumn<string>(
                name: "summary",
                table: "audits",
                type: "TEXT",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "failed_during",
                table: "audits");

            migrationBuilder.DropColumn(
                name: "friction",
                table: "audits");

            migrationBuilder.DropColumn(
                name: "summary",
                table: "audits");
        }
    }
}
