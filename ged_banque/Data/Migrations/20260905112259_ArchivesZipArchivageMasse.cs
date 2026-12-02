using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class ArchivesZipArchivageMasse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArchivesZip",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NomFichier = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CheminFichier = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Annee = table.Column<int>(type: "int", nullable: false),
                    Numero = table.Column<int>(type: "int", nullable: false),
                    SegmentType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TypeDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DateArchivage = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NombreDocuments = table.Column<int>(type: "int", nullable: false),
                    NombreFichiers = table.Column<int>(type: "int", nullable: false),
                    TailleOctets = table.Column<long>(type: "bigint", nullable: false),
                    CreeParId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DateCreation = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DateDerniereMAJ = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchivesZip", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArchivesZip_Employes_CreeParId",
                        column: x => x.CreeParId,
                        principalTable: "Employes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ArchivesZip_TypesDocument_TypeDocumentId",
                        column: x => x.TypeDocumentId,
                        principalTable: "TypesDocument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EntreesArchiveZip",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ArchiveZipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NomFichierDansZip = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ReferenceDocument = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    NumeroVersion = table.Column<int>(type: "int", nullable: false),
                    TailleOctets = table.Column<long>(type: "bigint", nullable: false),
                    DateCreation = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DateDerniereMAJ = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EntreesArchiveZip", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EntreesArchiveZip_ArchivesZip_ArchiveZipId",
                        column: x => x.ArchiveZipId,
                        principalTable: "ArchivesZip",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EntreesArchiveZip_Documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "Documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EntreesArchiveZip_Versions_VersionDocumentId",
                        column: x => x.VersionDocumentId,
                        principalTable: "Versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArchivesZip_Annee_Numero",
                table: "ArchivesZip",
                columns: new[] { "Annee", "Numero" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArchivesZip_CreeParId",
                table: "ArchivesZip",
                column: "CreeParId");

            migrationBuilder.CreateIndex(
                name: "IX_ArchivesZip_NomFichier",
                table: "ArchivesZip",
                column: "NomFichier",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArchivesZip_TypeDocumentId",
                table: "ArchivesZip",
                column: "TypeDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_EntreesArchiveZip_ArchiveZipId_NomFichierDansZip",
                table: "EntreesArchiveZip",
                columns: new[] { "ArchiveZipId", "NomFichierDansZip" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EntreesArchiveZip_DocumentId",
                table: "EntreesArchiveZip",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_EntreesArchiveZip_VersionDocumentId",
                table: "EntreesArchiveZip",
                column: "VersionDocumentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EntreesArchiveZip");

            migrationBuilder.DropTable(
                name: "ArchivesZip");
        }
    }
}
