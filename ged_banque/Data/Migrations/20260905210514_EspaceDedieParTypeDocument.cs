using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class EspaceDedieParTypeDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EstEspaceDedie",
                table: "TypesDocument",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Icone",
                table: "TypesDocument",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LibelleCreation",
                table: "TypesDocument",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LibellePluriel",
                table: "TypesDocument",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Slug",
                table: "TypesDocument",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: false,
                defaultValue: "");

            // Types déjà en base : ils reçoivent leur adresse d'espace et gardent leur page.
            // Sans ce rattrapage, tous auraient un slug vide et l'index unique échouerait.
            migrationBuilder.Sql(@"
                UPDATE [TypesDocument] SET [Slug] = 'notes-de-service', [EstEspaceDedie] = 1,
                       [LibellePluriel] = N'Notes de service', [LibelleCreation] = N'Nouvelle note de service',
                       [Icone] = 'bi-journal-text'
                WHERE [CodeReference] = 'NSE';

                UPDATE [TypesDocument] SET [Slug] = 'procedures', [EstEspaceDedie] = 1,
                       [LibellePluriel] = N'Procédures', [LibelleCreation] = N'Nouvelle procédure',
                       [Icone] = 'bi-clipboard-check'
                WHERE [CodeReference] = 'PRO';

                -- Tout autre type existant : slug dérivé du nom (accents retirés via une
                -- collation insensible aux accents), espace dédié activé.
                UPDATE [TypesDocument]
                SET [Slug] = LOWER(REPLACE(REPLACE(REPLACE(REPLACE(
                        RTRIM(LTRIM(CONVERT(varchar(80), [Nom]) COLLATE SQL_Latin1_General_CP1253_CI_AI)),
                        ' ', '-'), '''', ''), '.', ''), '/', '-')),
                    [EstEspaceDedie] = 1,
                    [Icone] = 'bi-folder'
                WHERE [Slug] = '' OR [Slug] IS NULL;

                -- Filet : si deux noms produisaient le même slug, on suffixe par le code.
                UPDATE t SET [Slug] = t.[Slug] + '-' + LOWER(t.[CodeReference])
                FROM [TypesDocument] t
                WHERE EXISTS (SELECT 1 FROM [TypesDocument] a
                              WHERE a.[Slug] = t.[Slug] AND a.[Id] <> t.[Id]);");

            migrationBuilder.CreateIndex(
                name: "IX_TypesDocument_Slug",
                table: "TypesDocument",
                column: "Slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TypesDocument_Slug",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "EstEspaceDedie",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "Icone",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "LibelleCreation",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "LibellePluriel",
                table: "TypesDocument");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "TypesDocument");
        }
    }
}
