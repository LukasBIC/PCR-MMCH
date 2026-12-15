using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>N2: aplikace běží pod rolí, která nemůže vypnout triggery ani přepsat audit a předání.</summary>
public class DatabaseRoleTests(SeparateDbRoleAppFactory app) : IClassFixture<SeparateDbRoleAppFactory>
{
    private async Task<PostgresException> AsAppAsync(string sql)
    {
        await using var c = new NpgsqlConnection(app.AppConnectionString);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        return await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Aplikace_pod_omezenou_roli_funguje_cely_tok()
    {
        // Aplikace se opravdu připojuje jako omezená role.
        var user = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Database
            .SqlQueryRaw<string>("SELECT current_user AS \"Value\"").SingleAsync());
        Assert.Equal(app.AppRole, user);

        var c = await app.SubmittedCaseAsync(received: false);
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync("role.mmch", Roles.Mmch));
        Assert.Equal(HttpStatusCode.OK, (await mmch.GetAsync($"/Mmch/Cases/{c.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateBrowser().GetAsync("/health/ready")).StatusCode);

        var handovers = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents
            .CountAsync(e => e.Action == AuditService.Actions.CaseSubmitted && e.CaseId == c.Id));
        Assert.Equal(1, handovers);
    }

    [Theory]
    [InlineData("ALTER TABLE audit_events DISABLE TRIGGER ALL", "42501")]                 // jen vlastník
    [InlineData("ALTER TABLE handovers DISABLE TRIGGER handovers_immutable", "42501")]
    [InlineData("DROP TRIGGER audit_events_no_update_delete ON audit_events", "42501")]
    [InlineData("UPDATE audit_events SET detail = 'x'", "42501")]                        // bez práva, ne až trigger
    [InlineData("DELETE FROM audit_events", "42501")]
    [InlineData("TRUNCATE audit_events", "42501")]
    [InlineData("DELETE FROM handovers", "42501")]
    [InlineData("UPDATE shred_year_changes SET reason = 'x'", "42501")]
    [InlineData("DELETE FROM shred_year_changes", "42501")]
    [InlineData("UPDATE offense_kind_changes SET reason = 'x'", "42501")]
    [InlineData("DELETE FROM offense_kind_changes", "42501")]
    [InlineData("DELETE FROM mmch_case_info", "42501")]
    [InlineData("DELETE FROM outbox_emails", "42501")]
    [InlineData("INSERT INTO \"__EFMigrationsHistory\" VALUES ('x', 'y')", "42501")]
    [InlineData("CREATE TABLE cizi (id int)", "42501")]
    [InlineData("CREATE ROLE dalsi_role", "42501")]
    public async Task Omezena_role_nemuze_menit_schema_ani_chranena_data(string sql, string sqlState)
    {
        await app.SubmittedCaseAsync(); // ať jsou v tabulkách řádky
        var ex = await AsAppAsync(sql);
        Assert.Equal(sqlState, ex.SqlState);
        // Triggery vrací stejný SQLSTATE – ověřit, že zásah zastavila oprávnění databáze, ne až trigger.
        Assert.Matches("^(permission denied|must be owner)", ex.MessageText);
    }

    [Fact]
    public async Task Migrate_je_opakovatelny_a_odmitne_spatnou_konfiguraci()
    {
        var o = new StringWriter();
        Assert.Equal(0, await CliCommands.RunAsync(app.Services, ["migrate"], o, new StringWriter()));
        Assert.Contains($"Aplikační role '{app.AppRole}'", o.ToString());
        Assert.DoesNotContain(app.AppRolePassword, o.ToString());
        Assert.Contains($"Skartační role '{app.ShredRole}'", o.ToString());
        Assert.DoesNotContain(app.ShredRolePassword, o.ToString());

        // Vlastník nesmí být zároveň aplikační rolí.
        await Assert.ThrowsAsync<ArgumentException>(() => DatabaseRoles.ApplyAsync(app.Db.ConnectionString, "spatne-jmeno", "x"));
        var owner = new NpgsqlConnectionStringBuilder(app.Db.ConnectionString).Username!;
        var ex = await Assert.ThrowsAsync<PostgresException>(() => DatabaseRoles.ApplyAsync(app.Db.ConnectionString, owner, "x"));
        Assert.Contains("vlastník", ex.MessageText);
    }

    [Fact]
    public async Task Odeslany_pripad_smaze_jen_skartacni_role()
    {
        var c = await app.SubmittedCaseAsync();
        // Aplikační role: trigger (DELETE na cases a přílohách má kvůli rozpracovaným případům).
        await using (var conn = new NpgsqlConnection(app.AppConnectionString))
        {
            await conn.OpenAsync();
            // Ani nastavení relace z režimu jednoho účtu nepomůže – rozhoduje skartační role.
            await using var cmd = new NpgsqlCommand("SELECT set_config('pcrmmch.shred_job', 'on', false); DELETE FROM cases WHERE id = @id", conn);
            cmd.Parameters.AddWithValue("id", c.Id);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("skartační", ex.MessageText);
        }
        // Skartační role nesmí měnit audit ani číst účty.
        await using (var conn = new NpgsqlConnection(app.ShredConnectionString))
        {
            await conn.OpenAsync();
            foreach (var sql in new[] { "UPDATE audit_events SET detail = 'x'", "DELETE FROM audit_events", "SELECT count(*) FROM users", "UPDATE cases SET title = 'x'" })
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
                Assert.Equal("42501", ex.SqlState);
            }
        }

        // Úloha (SHRED_ENABLED=true) maže pod skartační rolí.
        var run = await app.WithScopeAsync(sp => sp.GetRequiredService<PcrMmch.Web.Services.Admin.ShredJob>().RunAsync());
        Assert.False(run.DryRun);
        Assert.Null(run.Error);
        Assert.Equal(0, run.Failed);
        Assert.Null(await app.GetCaseAsync(c.Id));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.RetentionPurged);
    }
}
