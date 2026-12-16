using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class PrestupceDatumSkartace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "offender_info",
                table: "cases",
                newName: "offender_surname");

            migrationBuilder.AlterColumn<string>(
                name: "reason",
                table: "shred_year_changes",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AddColumn<DateOnly>(
                name: "new_date",
                table: "shred_year_changes",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "old_date",
                table: "shred_year_changes",
                type: "date",
                nullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "shred_year",
                table: "cases",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<DateOnly>(
                name: "initial_shred_date",
                table: "cases",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "offender_birth_date",
                table: "cases",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "offender_given_name",
                table: "cases",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            // Datum skartace z okamžiku odeslání (to, které je v protokolu a vidí PČR): dosavadní pravidlo – den a měsíc
            // odeslání v roce zadaném PČR (bez úprav MMCH); 29. 2. v nepřestupném roce → 28. 2.
            migrationBuilder.Sql("""
                UPDATE cases c SET initial_shred_date = make_date(c.shred_year, x.m, LEAST(x.d,
                        EXTRACT(DAY FROM (make_date(c.shred_year, x.m, 1) + INTERVAL '1 month - 1 day'))::int))
                FROM (
                    SELECT h.case_id,
                           EXTRACT(MONTH FROM (h.submitted_at AT TIME ZONE 'Europe/Prague'))::int AS m,
                           EXTRACT(DAY FROM (h.submitted_at AT TIME ZONE 'Europe/Prague'))::int AS d
                    FROM handovers h
                ) x
                WHERE x.case_id = c.id AND c.shred_year IS NOT NULL AND c.shred_year > 0;
                -- Rozpracované případy rok skartace nemají (datum určí odeslání).
                UPDATE cases SET shred_year = NULL WHERE status = 0;
                """);

            // Rozdělení dosavadního pole „Přestupce“ (offender_info → offender_surname) – viz OffenderMigration.
            migrationBuilder.Sql(OffenderMigration.UpSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(OffenderMigration.DownSql);
            migrationBuilder.Sql("""
                UPDATE cases SET shred_year = COALESCE(EXTRACT(YEAR FROM shred_date)::int, 0) WHERE shred_year IS NULL;
                UPDATE shred_year_changes SET reason = 'změna data skartace' WHERE reason IS NULL;
                """);

            migrationBuilder.DropColumn(
                name: "new_date",
                table: "shred_year_changes");

            migrationBuilder.DropColumn(
                name: "old_date",
                table: "shred_year_changes");

            migrationBuilder.DropColumn(
                name: "initial_shred_date",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "offender_birth_date",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "offender_given_name",
                table: "cases");

            migrationBuilder.RenameColumn(
                name: "offender_surname",
                table: "cases",
                newName: "offender_info");

            migrationBuilder.AlterColumn<string>(
                name: "reason",
                table: "shred_year_changes",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "shred_year",
                table: "cases",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
