using System.Text.RegularExpressions;
using Npgsql;

namespace PcrMmch.Web.Data;

/// <summary>
/// Oddělení databázových rolí (N2). Tabulky vlastní role, pod kterou běží <c>migrate</c> (ConnectionStrings:Owner).
/// Aplikace se připojuje jako <see cref="Infrastructure.DatabaseOptions.AppRole"/>: nevlastní žádnou tabulku, takže
/// nemůže měnit schéma ani vypnout triggery (ALTER TABLE … DISABLE TRIGGER vyžaduje vlastnictví), a navíc nemá
/// UPDATE/DELETE na auditu a historii změn roku skartace a druhu přestupku, DELETE na předáních ani zápis do historie migrací.
/// Granty se nastavují při každém <c>migrate</c> znovu (pokryjí i nové tabulky) a heslo role se tím i rotuje.
/// </summary>
public static partial class DatabaseRoles
{
    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex RoleNamePattern();

    public static bool IsValidRoleName(string name) => RoleNamePattern().IsMatch(name);

    // Jméno a heslo se do DO bloku předávají přes set_config (parametry), do příkazů je vkládá format() s %I/%L.
    private const string Sql = """
        DO $$
        DECLARE
            r text := current_setting('pcrmmch.app_role');
            p text := current_setting('pcrmmch.app_password');
        BEGIN
            IF r = current_user THEN
                RAISE EXCEPTION 'Aplikační role nesmí být stejná jako vlastník schématu (%).', r;
            END IF;
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
                EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD %L', r, p);
            ELSE
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r
                           AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)) THEN
                    RAISE EXCEPTION 'Aplikační role % má nadbytečná oprávnění (superuser/createdb/createrole/replication/bypassrls).', r;
                END IF;
                EXECUTE format('ALTER ROLE %I LOGIN PASSWORD %L', r, p);
            END IF;
            IF EXISTS (SELECT 1 FROM pg_auth_members m JOIN pg_roles u ON u.oid = m.member WHERE u.rolname = r) THEN
                RAISE EXCEPTION 'Aplikační role % je členem jiné role – mohla by převzít její oprávnění.', r;
            END IF;
            IF EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                       WHERE n.nspname = 'public' AND pg_get_userbyid(c.relowner) = r) THEN
                RAISE EXCEPTION 'Aplikační role % vlastní objekty ve schématu public.', r;
            END IF;

            EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), r);
            EXECUTE format('REVOKE CREATE ON SCHEMA public FROM %I', r);
            EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', r);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA public FROM %I', r);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', r);
            EXECUTE format('REVOKE UPDATE, DELETE ON audit_events FROM %I', r);
            EXECUTE format('REVOKE DELETE ON handovers FROM %I', r);
            -- Skartace (0.9.1): evidenci MMCH, frontu avíz a běhy skartace maže jen skartační role.
            EXECUTE format('REVOKE DELETE ON mmch_case_info, outbox_emails, shred_runs FROM %I', r);
            EXECUTE format('REVOKE UPDATE, DELETE ON shred_year_changes FROM %I', r);
            EXECUTE format('REVOKE UPDATE, DELETE ON offense_kind_changes FROM %I', r);
            EXECUTE format('REVOKE INSERT, UPDATE, DELETE ON "__EFMigrationsHistory" FROM %I', r);
            EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM %I', r);
            EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO %I', r);
        END
        $$;
        """;

    /// <summary>
    /// Skartační role (0.9.1): jediná smí mazat odeslané případy, předání, evidenci MMCH, historii a frontu avíz
    /// (granty + triggery přes funkci pcrmmch_shred_role()). Bez hesla se nezakládá a funkce vrací '' = nikdo nesmí.
    /// </summary>
    private const string ShredSql = """
        DO $$
        DECLARE
            r text := current_setting('pcrmmch.shred_role');
            p text := current_setting('pcrmmch.shred_password');
            a text := current_setting('pcrmmch.app_role');
        BEGIN
            IF r = '' THEN
                EXECUTE format('CREATE OR REPLACE FUNCTION pcrmmch_shred_role() RETURNS text LANGUAGE sql STABLE AS %L', 'SELECT ''''::text');
                RETURN;
            END IF;
            IF r = current_user OR r = a THEN
                RAISE EXCEPTION 'Skartační role musí být samostatná (ne vlastník ani aplikační role).';
            END IF;
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
                EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD %L', r, p);
            ELSE
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r
                           AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)) THEN
                    RAISE EXCEPTION 'Skartační role % má nadbytečná oprávnění.', r;
                END IF;
                EXECUTE format('ALTER ROLE %I LOGIN PASSWORD %L', r, p);
            END IF;
            IF EXISTS (SELECT 1 FROM pg_auth_members m JOIN pg_roles u ON u.oid = m.member WHERE u.rolname = r) THEN
                RAISE EXCEPTION 'Skartační role % je členem jiné role.', r;
            END IF;
            EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), r);
            EXECUTE format('REVOKE CREATE ON SCHEMA public FROM %I', r);
            EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', r);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA public FROM %I', r);
            EXECUTE format('GRANT SELECT, DELETE ON cases, case_offenders, attachments, handovers, mmch_case_info, shred_year_changes, offense_kind_changes, outbox_emails TO %I', r);
            -- Zámek řádku (FOR UPDATE) vyžaduje právo UPDATE aspoň na jeden sloupec.
            EXECUTE format('GRANT UPDATE (updated_at) ON cases TO %I', r);
            EXECUTE format('GRANT INSERT ON audit_events TO %I', r);
            EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM %I', r);
            EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO %I', r);
            -- purge-test-cases --reset-numbering: setval na číslování předání (jen když v DB nezůstal žádný případ).
            EXECUTE format('GRANT UPDATE ON SEQUENCE handover_number_seq TO %I', r);
            EXECUTE format('CREATE OR REPLACE FUNCTION pcrmmch_shred_role() RETURNS text LANGUAGE sql STABLE AS %L', format('SELECT %L::text', r));
        END
        $$;
        """;

    /// <summary>Založí/aktualizuje aplikační roli a nastaví její oprávnění. Volá se pod vlastníkem schématu po migracích.</summary>
    public static Task ApplyAsync(string ownerConnectionString, string role, string password, CancellationToken ct = default) =>
        ApplyAsync(ownerConnectionString, role, password, null, null, ct);

    /// <summary>Aplikační a (je-li heslo) skartační role.</summary>
    public static async Task ApplyAsync(string ownerConnectionString, string role, string password, string? shredRole, string? shredPassword,
        CancellationToken ct = default)
    {
        var withShred = !string.IsNullOrEmpty(shredPassword);
        if (withShred && (shredRole is null || !IsValidRoleName(shredRole)))
            throw new ArgumentException("Neplatné jméno skartační role (povoleno a–z, 0–9, _).", nameof(shredRole));
        if (!IsValidRoleName(role)) throw new ArgumentException("Neplatné jméno aplikační role (povoleno a–z, 0–9, _).", nameof(role));
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Chybí heslo aplikační role.", nameof(password));

        await using var conn = new NpgsqlConnection(ownerConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('pcrmmch.app_role', @r, true), set_config('pcrmmch.app_password', @p, true)", conn, tx))
        {
            set.Parameters.AddWithValue("r", role);
            set.Parameters.AddWithValue("p", password);
            await set.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd = new NpgsqlCommand(Sql, conn, tx))
            await cmd.ExecuteNonQueryAsync(ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('pcrmmch.shred_role', @r, true), set_config('pcrmmch.shred_password', @p, true)", conn, tx))
        {
            set.Parameters.AddWithValue("r", withShred ? shredRole! : "");
            set.Parameters.AddWithValue("p", withShred ? shredPassword! : "");
            await set.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd = new NpgsqlCommand(ShredSql, conn, tx))
            await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}
