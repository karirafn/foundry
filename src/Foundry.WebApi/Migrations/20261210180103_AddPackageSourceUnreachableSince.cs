using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foundry.WebApi.Migrations
{
    /// <inheritdoc />
    public partial class AddPackageSourceUnreachableSince : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "unreachable_reason",
                table: "package_source_probes",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "unreachable_since",
                table: "package_source_probes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                "UPDATE monitored_repositories SET eligibility = REPLACE(eligibility, 'package-source-unreachable:', 'package-source-unreadable:') WHERE eligibility LIKE '%package-source-unreachable:%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE monitored_repositories SET eligibility = REPLACE(eligibility, 'package-source-unreadable:', 'package-source-unreachable:') WHERE eligibility LIKE '%package-source-unreadable:%';");

            // Earlier code knows no 'unchecked' outcome; such a row only records an Unreachable check of a pair never answered.
            migrationBuilder.Sql("DELETE FROM package_source_probes WHERE outcome = 'unchecked';");

            migrationBuilder.DropColumn(
                name: "unreachable_reason",
                table: "package_source_probes");

            migrationBuilder.DropColumn(
                name: "unreachable_since",
                table: "package_source_probes");
        }
    }
}
