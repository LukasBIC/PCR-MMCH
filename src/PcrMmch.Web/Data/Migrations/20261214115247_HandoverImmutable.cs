using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PcrMmch.Web.Data.Migrations
{
    /// <summary>
    /// Záznam o předání je technicky neměnný: nelze ho smazat ani změnit jeho identitu (číslo, případ, čas,
    /// předávajícího, otisk protokolu). Snímek a cesta k protokolu zůstávají měnitelné jen kvůli budoucímu
    /// výmazu osobních údajů podle retenčního pravidla (CLAUDE.md bod 3 – Uchování a výmaz).
    /// </summary>
    public partial class HandoverImmutable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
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
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER handovers_immutable
                    BEFORE UPDATE OR DELETE ON handovers
                    FOR EACH ROW EXECUTE FUNCTION handovers_immutable();

                CREATE TRIGGER handovers_no_truncate
                    BEFORE TRUNCATE ON handovers
                    FOR EACH STATEMENT EXECUTE FUNCTION handovers_immutable();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS handovers_no_truncate ON handovers;
                DROP TRIGGER IF EXISTS handovers_immutable ON handovers;
                DROP FUNCTION IF EXISTS handovers_immutable();
                """);
        }
    }
}
