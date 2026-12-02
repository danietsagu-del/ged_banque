using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOperationalIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_DemandesAcces_Statut",
                table: "DemandesAcces",
                column: "Statut");

            migrationBuilder.CreateIndex(
                name: "IX_CourrielsSortants_CorpsExpireLe",
                table: "CourrielsSortants",
                column: "CorpsExpireLe");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_DateHeure",
                table: "AuditLogs",
                column: "DateHeure");

            migrationBuilder.CreateIndex(
                name: "IX_AnomaliesLog_EstResolue",
                table: "AnomaliesLog",
                column: "EstResolue");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DemandesAcces_Statut",
                table: "DemandesAcces");

            migrationBuilder.DropIndex(
                name: "IX_CourrielsSortants_CorpsExpireLe",
                table: "CourrielsSortants");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_DateHeure",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_AnomaliesLog_EstResolue",
                table: "AnomaliesLog");
        }
    }
}
