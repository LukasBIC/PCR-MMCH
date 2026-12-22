using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <summary>
    /// 0.14.0: více přestupců u případu – tabulka case_offenders (pořadí position), stávající přestupce každého případu
    /// se převede jako první (position 0) a teprve pak se zahodí sloupce cases.offender_*.
    /// </summary>
    public partial class VicePrestupcu : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "case_offenders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    surname = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    given_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    birth_date = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_case_offenders", x => x.id);
                    table.ForeignKey(
                        name: "fk_case_offenders_cases_case_id",
                        column: x => x.case_id,
                        principalTable: "cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_case_offenders_case_id_position",
                table: "case_offenders",
                columns: new[] { "case_id", "position" },
                unique: true);

            // Převod bez ztráty: dosavadní přestupce každého případu → pořadí 0. Snímky předání a PDF se nemění.
            migrationBuilder.Sql("""
                INSERT INTO case_offenders (id, case_id, position, surname, given_name, birth_date)
                SELECT gen_random_uuid(), c.id, 0, c.offender_surname, c.offender_given_name, c.offender_birth_date
                FROM cases c;

                DO $chk$
                BEGIN
                    IF (SELECT count(*) FROM cases) <> (SELECT count(*) FROM case_offenders) THEN
                        RAISE EXCEPTION 'Převod přestupců: počet záznamů nesouhlasí, migrace se ruší.';
                    END IF;
                END
                $chk$;
                """);

            migrationBuilder.DropColumn(
                name: "offender_birth_date",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "offender_given_name",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "offender_surname",
                table: "cases");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Návrat na 0.13.x: do případu se vrátí jen první přestupce (další by se ztratili – vrácení jen po záloze).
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

            migrationBuilder.AddColumn<string>(
                name: "offender_surname",
                table: "cases",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE cases c SET offender_surname = o.surname, offender_given_name = o.given_name, offender_birth_date = o.birth_date
                FROM case_offenders o WHERE o.case_id = c.id AND o.position = 0;
                """);

            migrationBuilder.DropTable(
                name: "case_offenders");
        }
    }
}
