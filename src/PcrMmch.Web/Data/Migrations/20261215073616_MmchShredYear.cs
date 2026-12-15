using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class MmchShredYear : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "shred_year_override",
                table: "mmch_case_info",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "shred_year_changes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    old_year = table.Column<int>(type: "integer", nullable: false),
                    new_year = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    changed_by_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shred_year_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_shred_year_changes_cases_case_id",
                        column: x => x.case_id,
                        principalTable: "cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_shred_year_changes_users_changed_by_id",
                        column: x => x.changed_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_mmch_case_info_shred_year_override",
                table: "mmch_case_info",
                column: "shred_year_override");

            migrationBuilder.CreateIndex(
                name: "ix_shred_year_changes_case_id_changed_at",
                table: "shred_year_changes",
                columns: new[] { "case_id", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_shred_year_changes_changed_by_id",
                table: "shred_year_changes",
                column: "changed_by_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "shred_year_changes");

            migrationBuilder.DropIndex(
                name: "ix_mmch_case_info_shred_year_override",
                table: "mmch_case_info");

            migrationBuilder.DropColumn(
                name: "shred_year_override",
                table: "mmch_case_info");
        }
    }
}
