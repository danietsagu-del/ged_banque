using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReferenceDataConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Checked BEFORE any index or column change (an AlterColumn over data that does not fit fails with error 2628):
            // nothing is merged, renamed or cut. Each message names what to decide.
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM [Directions] GROUP BY [Code] HAVING COUNT(*) > 1)
                    THROW 50011, N'Migration ReferenceDataConstraints refusée : deux directions portent le même code. Aucune ligne n''est modifiée : corrigez les codes en double.', 1;
                IF EXISTS (SELECT 1 FROM [TypesDocument] GROUP BY [Nom] HAVING COUNT(*) > 1)
                    THROW 50012, N'Migration ReferenceDataConstraints refusée : deux types de document portent le même nom. Aucune ligne n''est modifiée : renommez-les.', 1;
                IF EXISTS (SELECT 1 FROM [Categories] GROUP BY [TypeDocumentId], [Nom] HAVING COUNT(*) > 1)
                    THROW 50013, N'Migration ReferenceDataConstraints refusée : un type de document a deux catégories de même nom. Aucune ligne n''est modifiée : renommez-les.', 1;
                IF EXISTS (SELECT 1 FROM [Directions] WHERE LEN([Code]) > 20 OR LEN([Nom]) > 200)
                   OR EXISTS (SELECT 1 FROM [TypesDocument] WHERE LEN([Nom]) > 100)
                   OR EXISTS (SELECT 1 FROM [Categories] WHERE LEN([Nom]) > 150)
                    THROW 50014, N'Migration ReferenceDataConstraints refusée : un code ou un nom dépasse la longueur maximale (direction 20/200, type 100, catégorie 150). Aucune donnée n''est tronquée.', 1;");

            migrationBuilder.DropIndex(
                name: "IX_Categories_TypeDocumentId",
                table: "Categories");

            migrationBuilder.AlterColumn<string>(
                name: "Nom",
                table: "TypesDocument",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Nom",
                table: "Directions",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Code",
                table: "Directions",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Nom",
                table: "Categories",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_TypesDocument_Nom",
                table: "TypesDocument",
                column: "Nom",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Directions_Code",
                table: "Directions",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Categories_TypeDocumentId_Nom",
                table: "Categories",
                columns: new[] { "TypeDocumentId", "Nom" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TypesDocument_Nom",
                table: "TypesDocument");

            migrationBuilder.DropIndex(
                name: "IX_Directions_Code",
                table: "Directions");

            migrationBuilder.DropIndex(
                name: "IX_Categories_TypeDocumentId_Nom",
                table: "Categories");

            migrationBuilder.AlterColumn<string>(
                name: "Nom",
                table: "TypesDocument",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100);

            migrationBuilder.AlterColumn<string>(
                name: "Nom",
                table: "Directions",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<string>(
                name: "Code",
                table: "Directions",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20);

            migrationBuilder.AlterColumn<string>(
                name: "Nom",
                table: "Categories",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(150)",
                oldMaxLength: 150);

            migrationBuilder.CreateIndex(
                name: "IX_Categories_TypeDocumentId",
                table: "Categories",
                column: "TypeDocumentId");
        }
    }
}
