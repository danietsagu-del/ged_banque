using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditLogMaxLengths : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Audit rows are never truncated. The check runs BEFORE the columns are narrowed: if an existing
            // row is longer than the new limit, nothing is changed and the migration stops with a clear message
            // (decide with the DPO using the AUDIT_TOO_LONG category of scripts/preflight.sql).
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM [AuditLogs] WHERE LEN([Acteur]) > 1024 OR LEN([Cible]) > 1024)
                    THROW 50001, N'Migration AddAuditLogMaxLengths refusée : des lignes d''audit existantes dépassent 1024 caractères (Acteur ou Cible). Aucune ligne n''est tronquée : voir la catégorie AUDIT_TOO_LONG de scripts/preflight.sql.', 1;");

            migrationBuilder.AlterColumn<string>(
                name: "Cible",
                table: "AuditLogs",
                type: "nvarchar(1024)",
                maxLength: 1024,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Acteur",
                table: "AuditLogs",
                type: "nvarchar(1024)",
                maxLength: 1024,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Cible",
                table: "AuditLogs",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(1024)",
                oldMaxLength: 1024);

            migrationBuilder.AlterColumn<string>(
                name: "Acteur",
                table: "AuditLogs",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(1024)",
                oldMaxLength: 1024);
        }
    }
}
