using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class RecuperationTemporaireDocumentArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ArchiveZipId",
                table: "DemandesAcces",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CheminFichierTemporaire",
                table: "DemandesAcces",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DateExtraction",
                table: "DemandesAcces",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NomFichierDansZip",
                table: "DemandesAcces",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Numero",
                table: "DemandesAcces",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_DemandesAcces_ArchiveZipId",
                table: "DemandesAcces",
                column: "ArchiveZipId");

            // Numérotation des demandes déjà en base, dans l'ordre chronologique : sans ce
            // rattrapage, toutes vaudraient 0 et l'index unique ci-dessous échouerait.
            migrationBuilder.Sql(@"
                WITH Numerotation AS (
                    SELECT [Id], ROW_NUMBER() OVER (ORDER BY [DateDemande], [Id]) AS [Rang]
                    FROM [DemandesAcces]
                )
                UPDATE d
                SET d.[Numero] = n.[Rang]
                FROM [DemandesAcces] d
                INNER JOIN Numerotation n ON n.[Id] = d.[Id];");

            migrationBuilder.CreateIndex(
                name: "IX_DemandesAcces_Numero",
                table: "DemandesAcces",
                column: "Numero",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_DemandesAcces_ArchivesZip_ArchiveZipId",
                table: "DemandesAcces",
                column: "ArchiveZipId",
                principalTable: "ArchivesZip",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DemandesAcces_ArchivesZip_ArchiveZipId",
                table: "DemandesAcces");

            migrationBuilder.DropIndex(
                name: "IX_DemandesAcces_ArchiveZipId",
                table: "DemandesAcces");

            migrationBuilder.DropIndex(
                name: "IX_DemandesAcces_Numero",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "ArchiveZipId",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "CheminFichierTemporaire",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "DateExtraction",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "NomFichierDansZip",
                table: "DemandesAcces");

            migrationBuilder.DropColumn(
                name: "Numero",
                table: "DemandesAcces");
        }
    }
}
