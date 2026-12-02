using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class EnforceUniqueEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nothing is merged or deleted: two accounts with the same address (case-insensitive), or a stored
            // NormalizedEmail that disagrees with the address, stop the migration BEFORE any change. Decide each case
            // with the business using the DUPLICATE_EMAIL and NORMALIZED_EMAIL_MISMATCH categories of scripts/preflight.sql.
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM [AspNetUsers] WHERE [Email] IS NOT NULL GROUP BY UPPER([Email]) HAVING COUNT(*) > 1)
                    THROW 50002, N'Migration EnforceUniqueEmail refusée : des comptes partagent la même adresse e-mail. Aucun compte n''est modifié : voir la catégorie DUPLICATE_EMAIL de scripts/preflight.sql.', 1;");
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM [AspNetUsers] WHERE [Email] IS NOT NULL AND ([NormalizedEmail] IS NULL OR [NormalizedEmail] <> UPPER([Email])))
                    THROW 50003, N'Migration EnforceUniqueEmail refusée : l''adresse normalisée de certains comptes ne correspond pas à leur e-mail. Aucun compte n''est modifié : voir la catégorie NORMALIZED_EMAIL_MISMATCH de scripts/preflight.sql.', 1;");

            migrationBuilder.DropIndex(
                name: "EmailIndex",
                table: "AspNetUsers");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail",
                unique: true,
                filter: "[NormalizedEmail] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "EmailIndex",
                table: "AspNetUsers");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail");
        }
    }
}
