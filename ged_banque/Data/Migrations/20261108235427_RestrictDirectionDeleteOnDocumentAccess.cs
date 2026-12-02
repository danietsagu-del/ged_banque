using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class RestrictDirectionDeleteOnDocumentAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DocumentDirectionAcces_Directions_DirectionsAutoriseesId",
                table: "DocumentDirectionAcces");

            migrationBuilder.AddForeignKey(
                name: "FK_DocumentDirectionAcces_Directions_DirectionsAutoriseesId",
                table: "DocumentDirectionAcces",
                column: "DirectionsAutoriseesId",
                principalTable: "Directions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DocumentDirectionAcces_Directions_DirectionsAutoriseesId",
                table: "DocumentDirectionAcces");

            migrationBuilder.AddForeignKey(
                name: "FK_DocumentDirectionAcces_Directions_DirectionsAutoriseesId",
                table: "DocumentDirectionAcces",
                column: "DirectionsAutoriseesId",
                principalTable: "Directions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
