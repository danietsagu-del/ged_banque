using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ged_banque.Data.Migrations
{
    /// <inheritdoc />
    public partial class LinkEmailsToAnnouncements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DirectionScope",
                table: "PublicationAnnouncements");

            migrationBuilder.AddColumn<Guid>(
                name: "PublicationAnnouncementId",
                table: "CourrielsSortants",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CourrielsSortants_PublicationAnnouncementId",
                table: "CourrielsSortants",
                column: "PublicationAnnouncementId");

            migrationBuilder.AddForeignKey(
                name: "FK_CourrielsSortants_PublicationAnnouncements_PublicationAnnouncementId",
                table: "CourrielsSortants",
                column: "PublicationAnnouncementId",
                principalTable: "PublicationAnnouncements",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CourrielsSortants_PublicationAnnouncements_PublicationAnnouncementId",
                table: "CourrielsSortants");

            migrationBuilder.DropIndex(
                name: "IX_CourrielsSortants_PublicationAnnouncementId",
                table: "CourrielsSortants");

            migrationBuilder.DropColumn(
                name: "PublicationAnnouncementId",
                table: "CourrielsSortants");

            migrationBuilder.AddColumn<string>(
                name: "DirectionScope",
                table: "PublicationAnnouncements",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");
        }
    }
}
