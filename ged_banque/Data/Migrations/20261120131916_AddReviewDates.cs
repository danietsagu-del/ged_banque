using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DateDerniereRevision",
                table: "Documents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DateProchaineRevision",
                table: "Documents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PeriodiciteRevisionMois",
                table: "Documents",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Documents_DateProchaineRevision",
                table: "Documents",
                column: "DateProchaineRevision");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_DateProchaineRevision",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "DateDerniereRevision",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "DateProchaineRevision",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "PeriodiciteRevisionMois",
                table: "Documents");
        }
    }
}
