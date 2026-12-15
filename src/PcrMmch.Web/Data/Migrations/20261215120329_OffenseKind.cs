using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class OffenseKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "mmch_groups",
                table: "users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "offense_kind_override",
                table: "mmch_case_info",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "offense_kind",
                table: "cases",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "offense_kind_changes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    old_kind = table.Column<int>(type: "integer", nullable: false),
                    new_kind = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    changed_by_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_offense_kind_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_offense_kind_changes_cases_case_id",
                        column: x => x.case_id,
                        principalTable: "cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_offense_kind_changes_users_changed_by_id",
                        column: x => x.changed_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cases_offense_kind",
                table: "cases",
                column: "offense_kind");

            migrationBuilder.CreateIndex(
                name: "ix_offense_kind_changes_case_id_changed_at",
                table: "offense_kind_changes",
                columns: new[] { "case_id", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_offense_kind_changes_changed_by_id",
                table: "offense_kind_changes",
                column: "changed_by_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "offense_kind_changes");

            migrationBuilder.DropIndex(
                name: "ix_cases_offense_kind",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "mmch_groups",
                table: "users");

            migrationBuilder.DropColumn(
                name: "offense_kind_override",
                table: "mmch_case_info");

            migrationBuilder.DropColumn(
                name: "offense_kind",
                table: "cases");
        }
    }
}
