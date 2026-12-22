using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddOwedBranchRulesWrite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "branch_rules_write_failed_at",
                table: "monitored_repositories",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "branch_rules_write_owed",
                table: "monitored_repositories",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "branch_rules_write_refused_at",
                table: "monitored_repositories",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "branch_rules_write_failed_at",
                table: "monitored_repositories");

            migrationBuilder.DropColumn(
                name: "branch_rules_write_owed",
                table: "monitored_repositories");

            migrationBuilder.DropColumn(
                name: "branch_rules_write_refused_at",
                table: "monitored_repositories");
        }
    }
}
