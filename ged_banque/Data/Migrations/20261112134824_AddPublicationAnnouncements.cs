using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicationAnnouncements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PublicationAnnouncements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SentByEmployeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SentAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(max)", maxLength: 5000, nullable: false),
                    RecipientCount = table.Column<int>(type: "int", nullable: false),
                    DirectionScope = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    DateCreation = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DateDerniereMAJ = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PublicationAnnouncements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PublicationAnnouncements_Documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "Documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PublicationAnnouncements_Employes_SentByEmployeId",
                        column: x => x.SentByEmployeId,
                        principalTable: "Employes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PublicationAnnouncements_Versions_VersionDocumentId",
                        column: x => x.VersionDocumentId,
                        principalTable: "Versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PublicationAnnouncements_DocumentId",
                table: "PublicationAnnouncements",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_PublicationAnnouncements_SentByEmployeId",
                table: "PublicationAnnouncements",
                column: "SentByEmployeId");

            migrationBuilder.CreateIndex(
                name: "IX_PublicationAnnouncements_VersionDocumentId",
                table: "PublicationAnnouncements",
                column: "VersionDocumentId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PublicationAnnouncements");
        }
    }
}
