using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class CategorieLieeAuTypeDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TypeDocumentId",
                table: "Categories",
                type: "uniqueidentifier",
                nullable: true);

            // Catégories déjà utilisées : type le plus fréquent parmi les documents rattachés.
            migrationBuilder.Sql(@"
UPDATE c
SET [TypeDocumentId] = d.[TypeDocumentId]
FROM [Categories] AS c
INNER JOIN (
    SELECT [CategorieId], [TypeDocumentId],
           ROW_NUMBER() OVER (PARTITION BY [CategorieId] ORDER BY COUNT(*) DESC) AS rn
    FROM [Documents]
    GROUP BY [CategorieId], [TypeDocumentId]
) AS d ON d.[CategorieId] = c.[Id] AND d.rn = 1
WHERE c.[TypeDocumentId] IS NULL;
");

            // Catégories encore orphelines : Note de service si elle existe, sinon n'importe quel type.
            migrationBuilder.Sql(@"
UPDATE c
SET [TypeDocumentId] = t.[Id]
FROM [Categories] AS c
CROSS JOIN (
    SELECT TOP 1 [Id] FROM [TypesDocument] WHERE [Nom] = N'Note de service'
) AS t
WHERE c.[TypeDocumentId] IS NULL;

UPDATE c
SET [TypeDocumentId] = t.[Id]
FROM [Categories] AS c
CROSS JOIN (
    SELECT TOP 1 [Id] FROM [TypesDocument] ORDER BY [DateCreation], [Id]
) AS t
WHERE c.[TypeDocumentId] IS NULL;
");

            migrationBuilder.AlterColumn<Guid>(
                name: "TypeDocumentId",
                table: "Categories",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Categories_TypeDocumentId",
                table: "Categories",
                column: "TypeDocumentId");

            migrationBuilder.AddForeignKey(
                name: "FK_Categories_TypesDocument_TypeDocumentId",
                table: "Categories",
                column: "TypeDocumentId",
                principalTable: "TypesDocument",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Categories_TypesDocument_TypeDocumentId",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Categories_TypeDocumentId",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "TypeDocumentId",
                table: "Categories");
        }
    }
}
