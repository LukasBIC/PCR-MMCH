using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Antivir : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "scan_attempts",
                table: "attachments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "scan_engine",
                table: "attachments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "scan_result",
                table: "attachments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            // Existující přílohy (z doby bez antiviru) = 4 „Nekontrolováno“. Po zapnutí antiviru je aplikace při startu
            // zařadí ke kontrole (Kontroluje se) a do té doby je nejde odeslat ani stáhnout. Výchozí hodnota se pak
            // zruší – stav vždy nastavuje aplikace.
            migrationBuilder.AddColumn<int>(
                name: "scan_status",
                table: "attachments",
                type: "integer",
                nullable: false,
                defaultValue: 4);
            migrationBuilder.Sql("ALTER TABLE attachments ALTER COLUMN scan_status DROP DEFAULT;");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "scanned_at",
                table: "attachments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_attachments_scan_status",
                table: "attachments",
                column: "scan_status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_attachments_scan_status",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "scan_attempts",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "scan_engine",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "scan_result",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "scan_status",
                table: "attachments");

            migrationBuilder.DropColumn(
                name: "scanned_at",
                table: "attachments");
        }
    }
}
