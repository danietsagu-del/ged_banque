using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveReadingAndReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The mandatory reading and the periodic review are removed from the application. Their in-app notifications (types 6 and 7)
            // would otherwise stay in the bell with a type nobody knows any more; no e-mail is tied to them, but the link is cleared anyway.
            migrationBuilder.Sql("DELETE FROM CourrielsSortants WHERE NotificationId IN (SELECT Id FROM Notifications WHERE [Type] IN (6, 7));");
            migrationBuilder.Sql("DELETE FROM Notifications WHERE [Type] IN (6, 7);");

            migrationBuilder.DropTable(
                name: "ReadAcknowledgments");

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
                name: "LectureObligatoire",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "PeriodiciteRevisionMois",
                table: "Documents");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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

            migrationBuilder.AddColumn<bool>(
                name: "LectureObligatoire",
                table: "Documents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "PeriodiciteRevisionMois",
                table: "Documents",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReadAcknowledgments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DateCreation = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DateDerniereMAJ = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeclaredAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MaxFraction = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    MaxPageSeen = table.Column<int>(type: "int", nullable: false),
                    PageCount = table.Column<int>(type: "int", nullable: false),
                    ReachedEnd = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReadAcknowledgments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReadAcknowledgments_Employes_EmployeId",
                        column: x => x.EmployeId,
                        principalTable: "Employes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReadAcknowledgments_Versions_VersionDocumentId",
                        column: x => x.VersionDocumentId,
                        principalTable: "Versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_DateProchaineRevision",
                table: "Documents",
                column: "DateProchaineRevision");

            migrationBuilder.CreateIndex(
                name: "IX_ReadAcknowledgments_EmployeId",
                table: "ReadAcknowledgments",
                column: "EmployeId");

            migrationBuilder.CreateIndex(
                name: "IX_ReadAcknowledgments_VersionDocumentId_EmployeId",
                table: "ReadAcknowledgments",
                columns: new[] { "VersionDocumentId", "EmployeId" },
                unique: true);
        }
    }
}
