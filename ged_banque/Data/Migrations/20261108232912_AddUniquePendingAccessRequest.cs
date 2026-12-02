using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUniquePendingAccessRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing duplicates (several pending requests of one user on one document) would make the unique index
            // fail: keep the most recent one, mark the older ones as refused with the reason "Doublon". Nothing is deleted.
            migrationBuilder.Sql(@"
WITH Ranked AS (
    SELECT [Id],
           ROW_NUMBER() OVER (PARTITION BY [DocumentId], [DemandeurId] ORDER BY [DateDemande] DESC, [Numero] DESC) AS Position
    FROM [DemandesAcces]
    WHERE [Statut] = 0
)
UPDATE da
SET da.[Statut] = 2,
    da.[MotifDecision] = N'Doublon',
    da.[DateTraitement] = da.[DateDemande],
    da.[NotificationLue] = 1
FROM [DemandesAcces] da
JOIN Ranked r ON r.[Id] = da.[Id]
WHERE r.Position > 1;");

            migrationBuilder.CreateIndex(
                name: "IX_DemandesAcces_DocumentId_DemandeurId_Pending",
                table: "DemandesAcces",
                columns: new[] { "DocumentId", "DemandeurId" },
                unique: true,
                filter: "[Statut] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DemandesAcces_DocumentId_DemandeurId_Pending",
                table: "DemandesAcces");
        }
    }
}
