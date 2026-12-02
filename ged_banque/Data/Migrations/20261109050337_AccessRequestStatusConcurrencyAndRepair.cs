using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccessRequestStatusConcurrencyAndRepair : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing accepted requests WITHOUT dates (legacy): an access with no end is invalid. If the default
            // 24-hour window since the decision is still open, the dates are computed; otherwise the request is revoked
            // and its temporary path is KEPT: the purge pass deletes the file first, then clears the path.
            migrationBuilder.Sql(@"
                UPDATE [DemandesAcces]
                SET [DateMiseADisposition] = [DateTraitement],
                    [DateExpirationAcces] = DATEADD(HOUR, 24, [DateTraitement])
                WHERE [Statut] = 1 AND [DateExpirationAcces] IS NULL AND [DateTraitement] IS NOT NULL
                  AND DATEADD(HOUR, 24, [DateTraitement]) > GETDATE();");
            migrationBuilder.Sql(@"
                UPDATE [DemandesAcces]
                SET [Statut] = 3,
                    [MotifDecision] = COALESCE([MotifDecision], N'Accès sans échéance révoqué à la mise à niveau.'),
                    [NotificationLue] = 1
                WHERE [Statut] = 1 AND [DateExpirationAcces] IS NULL;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
