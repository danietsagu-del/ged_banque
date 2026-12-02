using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class BlocageDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EstBloque",
                table: "Documents",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EstBloque",
                table: "Documents");
        }
    }
}
