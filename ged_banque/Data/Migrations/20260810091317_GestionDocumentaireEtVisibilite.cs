using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    public partial class GestionDocumentaireEtVisibilite : Migration
    {
        
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "VisibleParTous",
                table: "Documents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "DocumentDirectionAcces",
                columns: table => new
                {
                    DirectionsAutoriseesId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentsAutorisesId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentDirectionAcces", x => new { x.DirectionsAutoriseesId, x.DocumentsAutorisesId });
                    table.ForeignKey(
                        name: "FK_DocumentDirectionAcces_Directions_DirectionsAutoriseesId",
                        column: x => x.DirectionsAutoriseesId,
                        principalTable: "Directions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentDirectionAcces_Documents_DocumentsAutorisesId",
                        column: x => x.DocumentsAutorisesId,
                        principalTable: "Documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentDirectionAcces_DocumentsAutorisesId",
                table: "DocumentDirectionAcces",
                column: "DocumentsAutorisesId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentDirectionAcces");

            migrationBuilder.DropColumn(
                name: "VisibleParTous",
                table: "Documents");
        }
    }
}
