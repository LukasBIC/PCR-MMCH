using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;

namespace PcrMmch.Tests;

public class DatabaseTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<NpgsqlConnection> OpenAsync()
    {
        var c = new NpgsqlConnection(app.Db.ConnectionString);
        await c.OpenAsync();
        return c;
    }

    [Fact]
    public void Migrace_jsou_aplikovane_a_odpovidaji_modelu()
    {
        app.WithScope(sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.Empty(db.Database.GetPendingMigrations());
            Assert.False(db.Database.HasPendingModelChanges(), "Model se liší od migrací – chybí nová migrace.");
            return 0;
        });
    }

    [Fact]
    public async Task Tabulky_maji_ocekavane_nazvy_a_unikatni_index_predani()
    {
        await using var c = await OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select tablename from pg_tables where schemaname='public' order by 1", c);
        var tables = new List<string>();
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) tables.Add(r.GetString(0));
        foreach (var t in new[] { "users", "roles", "user_roles", "cases", "attachments", "handovers", "mmch_case_info", "audit_events", "outbox_emails" })
            Assert.Contains(t, tables);

        await using var ix = new NpgsqlCommand(
            "select indexdef from pg_indexes where tablename='handovers' and indexname='ix_handovers_case_id'", c);
        var def = (string?)await ix.ExecuteScalarAsync();
        Assert.NotNull(def);
        Assert.Contains("UNIQUE", def);
        Assert.Contains("(case_id)", def);
    }

    [Fact]
    public async Task Migrate_zalozi_vsechny_role()
    {
        await using var c = await OpenAsync();
        await using var cmd = new NpgsqlCommand("select string_agg(name, ',' order by name) from roles", c);
        Assert.Equal("Admin,Mmch,Pcr", await cmd.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("update audit_events set detail = 'zmeneno'")]
    [InlineData("delete from audit_events")]
    [InlineData("truncate audit_events")]
    public async Task Audit_nelze_zmenit_ani_smazat(string sql)
    {
        await using var c = await OpenAsync();
        await using (var ins = new NpgsqlCommand(
            "insert into audit_events(at, user_name, action, success) values (now(), 'test', 'test.event', true)", c))
            await ins.ExecuteNonQueryAsync();

        await using var cmd = new NpgsqlCommand(sql, c);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Contains("pouze pro zápis", ex.MessageText);
    }

    [Theory]
    [InlineData("CaseId", "case_id")]
    [InlineData("IpAddress", "ip_address")]
    [InlineData("PK_cases", "pk_cases")]
    [InlineData("IX_attachments_StorageKey", "ix_attachments_storage_key")]
    [InlineData("Sha256", "sha256")]
    [InlineData("xmin", "xmin")]
    public void ToSnakeCase(string input, string expected) => Assert.Equal(expected, AppDbContext.ToSnakeCase(input));
}
