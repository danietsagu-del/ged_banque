using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExpirationCopieTemporaire : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DateExpirationAcces",
                table: "DemandesAcces",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DateMiseADisposition",
                table: "DemandesAcces",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DateSuppressionCopie",
                table: "DemandesAcces",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DateExpirationAcces",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "DateMiseADisposition",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "DateSuppressionCopie",
                table: "DemandesAcces");
        }
    }
}
