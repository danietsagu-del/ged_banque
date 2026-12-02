using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class CodeReferenceTypeDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Colonne d'abord nullable : les types déjà présents (Note de service, Procédure)
            // recevraient sinon tous '' et l'index unique ferait échouer MigrateAsync au démarrage.
            migrationBuilder.AddColumn<string>(
                name: "CodeReference",
                table: "TypesDocument",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DernierNumero",
                table: "TypesDocument",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql(@"
UPDATE [TypesDocument]
SET [CodeReference] = N'NSE'
WHERE [Nom] = N'Note de service'
  AND ([CodeReference] IS NULL OR LTRIM(RTRIM([CodeReference])) = N'');

UPDATE [TypesDocument]
SET [CodeReference] = N'PRO'
WHERE [Nom] = N'Procédure'
  AND ([CodeReference] IS NULL OR LTRIM(RTRIM([CodeReference])) = N'');

;WITH restante AS (
    SELECT [Id], ROW_NUMBER() OVER (ORDER BY [DateCreation], [Id]) AS n
    FROM [TypesDocument]
    WHERE [CodeReference] IS NULL OR LTRIM(RTRIM([CodeReference])) = N''
)
UPDATE t
SET [CodeReference] = N'T' + RIGHT(REPLICATE(N'0', 3) + CAST(r.n AS nvarchar(10)), 3)
FROM [TypesDocument] AS t
INNER JOIN restante AS r ON t.[Id] = r.[Id];
");

            migrationBuilder.AlterColumn<string>(
                name: "CodeReference",
                table: "TypesDocument",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(10)",
                oldMaxLength: 10,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TypesDocument_CodeReference",
                table: "TypesDocument",
                column: "CodeReference",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TypesDocument_CodeReference",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "CodeReference",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "DernierNumero",
                table: "TypesDocument");
        }
    }
}
