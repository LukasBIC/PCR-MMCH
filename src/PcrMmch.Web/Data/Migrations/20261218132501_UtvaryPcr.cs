using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class UtvaryPcr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "unit_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pcr_unit_id",
                table: "cases",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pcr_units",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pcr_units", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_users_unit_id",
                table: "users",
                column: "unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_cases_pcr_unit_id",
                table: "cases",
                column: "pcr_unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_pcr_units_name",
                table: "pcr_units",
                column: "name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_cases_pcr_units_pcr_unit_id",
                table: "cases",
                column: "pcr_unit_id",
                principalTable: "pcr_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_users_pcr_units_unit_id",
                table: "users",
                column: "unit_id",
                principalTable: "pcr_units",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Převod: z dosavadního textu „Útvar“ u uživatelů PČR vznikne číselník (sjednocené mezery, bez ohledu na
            // velikost písmen), uživatelé se na něj napojí a případy dostanou útvar svého autora. Text v profilu se
            // sjednotí s názvem z číselníku. Uživatelé jiných rolí ani bez útvaru se nemění.
            migrationBuilder.Sql("""
                INSERT INTO pcr_units (id, name, is_active, created_at)
                SELECT gen_random_uuid(), name, true, now()
                FROM (SELECT DISTINCT ON (lower(n)) n AS name
                      FROM (SELECT btrim(regexp_replace(u.unit, '\s+', ' ', 'g')) AS n
                            FROM users u
                            JOIN user_roles ur ON ur.user_id = u.id
                            JOIN roles r ON r.id = ur.role_id AND r.name = 'Pcr'
                            WHERE u.unit IS NOT NULL AND u.deleted_at IS NULL) s
                      WHERE n <> ''
                      ORDER BY lower(n), n) d;

                UPDATE users u SET unit_id = p.id, unit = p.name
                FROM pcr_units p, user_roles ur, roles r
                WHERE ur.user_id = u.id AND r.id = ur.role_id AND r.name = 'Pcr' AND u.deleted_at IS NULL
                  AND lower(btrim(regexp_replace(u.unit, '\s+', ' ', 'g'))) = lower(p.name);

                UPDATE cases c SET pcr_unit_id = u.unit_id
                FROM users u WHERE u.id = c.created_by_id AND u.unit_id IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_cases_pcr_units_pcr_unit_id",
                table: "cases");

            migrationBuilder.DropForeignKey(
                name: "fk_users_pcr_units_unit_id",
                table: "users");

            migrationBuilder.DropTable(
                name: "pcr_units");

            migrationBuilder.DropIndex(
                name: "ix_users_unit_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_cases_pcr_unit_id",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "unit_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "pcr_unit_id",
                table: "cases");
        }
    }
}
