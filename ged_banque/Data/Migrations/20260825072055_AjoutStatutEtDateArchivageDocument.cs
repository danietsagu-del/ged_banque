using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AjoutStatutEtDateArchivageDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Statut",
                table: "Documents",
                type: "int",
                nullable: false,
                defaultValue: 0); // 0 = StatutDocument.EnCours (vérifiez l'ordre de votre enum)

            migrationBuilder.AddColumn<DateTime>(
                name: "DateArchivage",
                table: "Documents",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Statut",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "DateArchivage",
                table: "Documents");
        }
    }
}