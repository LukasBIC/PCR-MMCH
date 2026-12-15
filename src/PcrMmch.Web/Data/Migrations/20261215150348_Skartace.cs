using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class Skartace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "shred_date",
                table: "cases",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "shred_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    dry_run = table.Column<bool>(type: "boolean", nullable: false),
                    due = table.Column<int>(type: "integer", nullable: false),
                    deleted = table.Column<int>(type: "integer", nullable: false),
                    blocked_not_received = table.Column<int>(type: "integer", nullable: false),
                    held = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    digest_queued = table.Column<bool>(type: "boolean", nullable: false),
                    error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shred_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cases_shred_date",
                table: "cases",
                column: "shred_date");

            migrationBuilder.CreateIndex(
                name: "ix_shred_runs_started_at",
                table: "shred_runs",
                column: "started_at");

            // Datum skartace stávajících předaných případů: den a měsíc odeslání (místní čas) v platném roce
            // skartace (úprava MMCH má přednost); 29. 2. v nepřestupném roce → 28. 2.
            migrationBuilder.Sql("""
                UPDATE cases c SET shred_date = make_date(x.y, x.m, LEAST(x.d,
                        EXTRACT(DAY FROM (make_date(x.y, x.m, 1) + INTERVAL '1 month - 1 day'))::int))
                FROM (
                    SELECT c2.id,
                           COALESCE(i.shred_year_override, c2.shred_year) AS y,
                           EXTRACT(MONTH FROM (h.submitted_at AT TIME ZONE 'Europe/Prague'))::int AS m,
                           EXTRACT(DAY FROM (h.submitted_at AT TIME ZONE 'Europe/Prague'))::int AS d
                    FROM cases c2
                    JOIN handovers h ON h.case_id = c2.id
                    LEFT JOIN mmch_case_info i ON i.case_id = c2.id
                ) x
                WHERE x.id = c.id;
                """);

            // Kdo smí skartovat: pcrmmch_shred_role() vrací jméno skartační role (nastaví migrate přes DatabaseRoles),
            // '' = nikdo, NULL = režim jednoho účtu (vývoj/testy) – tam rozhoduje nastavení transakce pcrmmch.shred_job.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION pcrmmch_shred_role() RETURNS text LANGUAGE sql STABLE AS $f$ SELECT NULL::text $f$;

                CREATE OR REPLACE FUNCTION pcrmmch_may_shred() RETURNS boolean
                LANGUAGE sql STABLE AS $f$
                    SELECT CASE WHEN pcrmmch_shred_role() IS NOT NULL
                                THEN pcrmmch_shred_role() <> '' AND current_user = pcrmmch_shred_role()
                                ELSE coalesce(current_setting('pcrmmch.shred_job', true), '') = 'on' END
                $f$;

                CREATE OR REPLACE FUNCTION handovers_immutable() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'TRUNCATE' THEN
                        RAISE EXCEPTION 'handovers: záznam o předání nelze smazat'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF TG_OP = 'DELETE' THEN
                        IF pcrmmch_may_shred() THEN RETURN OLD; END IF;
                        RAISE EXCEPTION 'handovers: záznam o předání smí smazat jen skartační úloha'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF NEW.id <> OLD.id OR NEW.case_id <> OLD.case_id OR NEW.sequence_number <> OLD.sequence_number
                       OR NEW.number <> OLD.number OR NEW.submitted_at <> OLD.submitted_at
                       OR NEW.submitted_by_id <> OLD.submitted_by_id OR NEW.protocol_sha256 <> OLD.protocol_sha256 THEN
                        RAISE EXCEPTION 'handovers: identifikační údaje předání nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF OLD.receipt_sha256 IS NOT NULL AND (NEW.receipt_sha256 IS DISTINCT FROM OLD.receipt_sha256
                       OR NEW.receipt_created_at IS DISTINCT FROM OLD.receipt_created_at) THEN
                        RAISE EXCEPTION 'handovers: potvrzení o převzetí nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                -- Odeslaný případ, jeho přílohy, evidenci MMCH a historii smí smazat jen skartační úloha.
                CREATE OR REPLACE FUNCTION pcrmmch_shred_guard() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'TRUNCATE' OR NOT pcrmmch_may_shred() THEN
                        -- Vnořené IF: výraz s OLD.<sloupec> se smí vyhodnotit jen u tabulky, která sloupec má.
                        IF TG_OP = 'DELETE' AND TG_TABLE_NAME = 'cases' THEN
                            IF OLD.status = 0 THEN
                                RETURN OLD; -- rozpracovaný případ PČR smí smazat autor
                            END IF;
                        ELSIF TG_OP = 'DELETE' AND TG_TABLE_NAME = 'attachments' THEN
                            IF NOT EXISTS (SELECT 1 FROM cases WHERE id = OLD.case_id AND status <> 0) THEN
                                RETURN OLD; -- příloha rozpracovaného (nebo právě mazaného rozpracovaného) případu
                            END IF;
                        END IF;
                        RAISE EXCEPTION '%: odeslaná data smí smazat jen skartační úloha', TG_TABLE_NAME
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN OLD;
                END;
                $$;

                CREATE TRIGGER cases_shred_guard BEFORE DELETE ON cases FOR EACH ROW EXECUTE FUNCTION pcrmmch_shred_guard();
                CREATE TRIGGER cases_no_truncate BEFORE TRUNCATE ON cases FOR EACH STATEMENT EXECUTE FUNCTION pcrmmch_shred_guard();
                CREATE TRIGGER attachments_shred_guard BEFORE DELETE ON attachments FOR EACH ROW EXECUTE FUNCTION pcrmmch_shred_guard();
                CREATE TRIGGER mmch_case_info_shred_guard BEFORE DELETE ON mmch_case_info FOR EACH ROW EXECUTE FUNCTION pcrmmch_shred_guard();
                CREATE TRIGGER shred_year_changes_shred_guard BEFORE DELETE ON shred_year_changes FOR EACH ROW EXECUTE FUNCTION pcrmmch_shred_guard();
                CREATE TRIGGER offense_kind_changes_shred_guard BEFORE DELETE ON offense_kind_changes FOR EACH ROW EXECUTE FUNCTION pcrmmch_shred_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS cases_shred_guard ON cases;
                DROP TRIGGER IF EXISTS cases_no_truncate ON cases;
                DROP TRIGGER IF EXISTS attachments_shred_guard ON attachments;
                DROP TRIGGER IF EXISTS mmch_case_info_shred_guard ON mmch_case_info;
                DROP TRIGGER IF EXISTS shred_year_changes_shred_guard ON shred_year_changes;
                DROP TRIGGER IF EXISTS offense_kind_changes_shred_guard ON offense_kind_changes;
                DROP FUNCTION IF EXISTS pcrmmch_shred_guard();

                CREATE OR REPLACE FUNCTION handovers_immutable() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
                        RAISE EXCEPTION 'handovers: záznam o předání nelze smazat'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF NEW.id <> OLD.id OR NEW.case_id <> OLD.case_id OR NEW.sequence_number <> OLD.sequence_number
                       OR NEW.number <> OLD.number OR NEW.submitted_at <> OLD.submitted_at
                       OR NEW.submitted_by_id <> OLD.submitted_by_id OR NEW.protocol_sha256 <> OLD.protocol_sha256 THEN
                        RAISE EXCEPTION 'handovers: identifikační údaje předání nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF OLD.receipt_sha256 IS NOT NULL AND (NEW.receipt_sha256 IS DISTINCT FROM OLD.receipt_sha256
                       OR NEW.receipt_created_at IS DISTINCT FROM OLD.receipt_created_at) THEN
                        RAISE EXCEPTION 'handovers: potvrzení o převzetí nelze měnit'
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                DROP FUNCTION IF EXISTS pcrmmch_may_shred();
                DROP FUNCTION IF EXISTS pcrmmch_shred_role();
                """);

            migrationBuilder.DropTable(
                name: "shred_runs");

            migrationBuilder.DropIndex(
                name: "ix_cases_shred_date",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "shred_date",
                table: "cases");
        }
    }
}
