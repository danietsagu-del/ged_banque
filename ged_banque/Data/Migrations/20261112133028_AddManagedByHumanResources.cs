using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddManagedByHumanResources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ManagedByHumanResources",
                table: "TypesDocument",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // The two historical types are the ones human resources manage (notes de service, procédures). Matched on the
            // reference code, never on the name (a name can be changed by an administrator).
            migrationBuilder.Sql("UPDATE [TypesDocument] SET [ManagedByHumanResources] = 1 WHERE [CodeReference] IN (N'NSE', N'PRO');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ManagedByHumanResources",
                table: "TypesDocument");
        }
    }
}
