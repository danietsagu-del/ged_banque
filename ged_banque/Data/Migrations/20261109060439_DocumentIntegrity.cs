using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class DocumentIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Repair BEFORE the unique indexes (nothing is deleted): of several active versions of a document only the
            // highest number stays active (the others get an end date); a duplicate version number becomes max + 1.
            migrationBuilder.Sql(@"
                WITH Ranked AS (
                    SELECT [Id], ROW_NUMBER() OVER (PARTITION BY [DocumentId] ORDER BY [NumeroVersion] DESC, [DateDebutValidite] DESC) AS Position
                    FROM [Versions] WHERE [EstActive] = 1
                )
                UPDATE v SET v.[EstActive] = 0, v.[DateFinValidite] = COALESCE(v.[DateFinValidite], GETDATE())
                FROM [Versions] v JOIN Ranked r ON r.[Id] = v.[Id] WHERE r.Position > 1;");
            migrationBuilder.Sql(@"
                WITH Duplicates AS (
                    SELECT [Id], [DocumentId],
                           ROW_NUMBER() OVER (PARTITION BY [DocumentId], [NumeroVersion] ORDER BY [DateDebutValidite], [Id]) AS Position
                    FROM [Versions]
                )
                UPDATE v SET v.[NumeroVersion] = (SELECT MAX([NumeroVersion]) FROM [Versions] x WHERE x.[DocumentId] = v.[DocumentId]) + d.Position - 1
                FROM [Versions] v JOIN Duplicates d ON d.[Id] = v.[Id] WHERE d.Position > 1;");

            migrationBuilder.DropIndex(
                name: "IX_Versions_DocumentId",
                table: "Versions");

            migrationBuilder.AddColumn<string>(
                name: "Sha256",
                table: "Versions",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SizeBytes",
                table: "Versions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ArchivedVia",
                table: "Documents",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastPublishedAt",
                table: "Documents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Documents",
                type: "rowversion",
                rowVersion: true,
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "Sha256",
                table: "ArchivesZip",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            // ArchivedVia backfill: an archive ZIP entry at least as recent as the archiving = Mass; an entry older than the
            // archiving = Single (a stale ZIP); imported documents = Import; everything else = Single.
            migrationBuilder.Sql(@"
                UPDATE d SET d.[ArchivedVia] = 3 FROM [Documents] d WHERE d.[Statut] = 1 AND d.[EstImporte] = 1;
                UPDATE d SET d.[ArchivedVia] = 2 FROM [Documents] d
                WHERE d.[Statut] = 1 AND d.[ArchivedVia] = 0 AND EXISTS (
                    SELECT 1 FROM [EntreesArchiveZip] e JOIN [ArchivesZip] z ON z.[Id] = e.[ArchiveZipId]
                    WHERE e.[DocumentId] = d.[Id] AND z.[DateArchivage] >= d.[DateArchivage]);
                UPDATE d SET d.[ArchivedVia] = 1 FROM [Documents] d WHERE d.[Statut] = 1 AND d.[ArchivedVia] = 0;");

            migrationBuilder.CreateIndex(
                name: "IX_Versions_DocumentId_Active",
                table: "Versions",
                column: "DocumentId",
                unique: true,
                filter: "[EstActive] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Versions_DocumentId_NumeroVersion",
                table: "Versions",
                columns: new[] { "DocumentId", "NumeroVersion" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Versions_DocumentId_Active",
                table: "Versions");

            migrationBuilder.DropIndex(
                name: "IX_Versions_DocumentId_NumeroVersion",
                table: "Versions");

            migrationBuilder.DropColumn(
                name: "Sha256",
                table: "Versions");

            migrationBuilder.DropColumn(
                name: "SizeBytes",
                table: "Versions");

            migrationBuilder.DropColumn(
                name: "ArchivedVia",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "LastPublishedAt",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "Sha256",
                table: "ArchivesZip");

            migrationBuilder.CreateIndex(
                name: "IX_Versions_DocumentId",
                table: "Versions",
                column: "DocumentId");
        }
    }
}
