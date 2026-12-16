using Microsoft.EntityFrameworkCore;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>
/// Migrace 0.10.0 (vlastní databáze – migruje se dolů na 0.9.x a zpět): rozdělení dosavadního textu „Přestupce“
/// na příjmení, jméno a datum narození (jednoznačné tvary), nejasné zůstanou celé v příjmení a vypíše je
/// <c>offender-review</c> / <c>migrate</c> bez osobních údajů; datum skartace z okamžiku odeslání se dopočte z roku PČR.
/// Jen syntetická data.
/// </summary>
public class OffenderMigrationTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task SqlAsync(string sql, params (string Name, object Value)[] ps)
    {
        await using var conn = new NpgsqlConnection(app.Db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    private Task MigrateAsync(string? target = null) => app.Db(async db =>
    {
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
        await migrator.MigrateAsync(target);
        return 0;
    });

    [Fact]
    public async Task Prestupce_se_rozdeli_jen_jednoznacne_nejasne_zustanou_v_prijmeni_a_vypisou_se()
    {
        var owner = await app.CreateUserAsync("pcr.migrace", Roles.Pcr);
        var cases = new (string Text, string Surname, string? Given, DateOnly? Born, bool Unclear)[]
        {
            ("Jan NOVÁK", "Novák", "Jan", null, false),
            ("NOVÁKOVÁ Jana, nar. 3. 4. 1985", "Nováková", "Jana", new DateOnly(1985, 4, 3), false),
            ("  Dvořák  ", "Dvořák", null, null, false),
            ("ŠŤASTNÁ-KOVÁŘOVÁ Eliška (nar. 1.12.1999)", "Šťastná-Kovářová", "Eliška", new DateOnly(1999, 12, 1), false),
            ("Jan Novák", "Jan Novák", null, null, true),
            ("Petr Ukázkový, Ukázková 12, Vzorov", "Petr Ukázkový, Ukázková 12, Vzorov", null, null, true),
            ("Marie Nováková Dvořáková", "Marie Nováková Dvořáková", null, null, true),
            ("Jan NOVÁK, nar. 31. 2. 1980", "Jan NOVÁK, nar. 31. 2. 1980", null, null, true),     // neplatné datum
        };
        var seeded = new List<Case>();
        foreach (var _ in cases) seeded.Add(await app.SeedCaseAsync(owner));
        var submitted = await app.SubmittedCaseAsync(received: true);
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == submitted.Id).Select(h => h.Number).SingleAsync());
        var submittedAt = await app.Db(db => db.Handovers.Where(h => h.CaseId == submitted.Id).Select(h => h.SubmittedAt).SingleAsync());

        // Stav verze 0.9.x: jedno textové pole a rok skartace zadaný PČR.
        await MigrateAsync("20261215150348_Skartace");
        for (var i = 0; i < cases.Length; i++)
            await SqlAsync("UPDATE cases SET offender_info = @t, shred_year = 2031 WHERE id = @id", ("t", cases[i].Text), ("id", seeded[i].Id));
        await SqlAsync("UPDATE cases SET offender_info = 'Jan Novák', shred_year = 2031 WHERE id = @id", ("id", submitted.Id));
        await MigrateAsync();

        for (var i = 0; i < cases.Length; i++)
        {
            var c = (await app.GetCaseAsync(seeded[i].Id))!;
            var e = cases[i];
            Assert.Equal((e.Surname, e.Given, e.Born), (c.OffenderSurname, c.OffenderGivenName, c.OffenderBirthDate));
            Assert.Null(c.ShredYear);                     // rozpracovaný: rok skartace se už nezadává
            Assert.Null(c.InitialShredDate);
        }
        Assert.Equal("NOVÁKOVÁ Jana", (await app.GetCaseAsync(seeded[1].Id))!.OffenderName);

        // Odeslaný případ: datum z protokolu dopočtené z roku PČR (den a měsíc odeslání v roce 2031).
        var sent = (await app.GetCaseAsync(submitted.Id))!;
        Assert.Equal(AppTime.ShredDate(submittedAt, 2031), sent.InitialShredDate);
        Assert.Equal(2031, sent.ShredYear);

        // Výpis nejasných: jen ČJ, číslo předání, id a důvod – žádné jméno.
        var o = new StringWriter();
        Assert.Equal(0, await CliCommands.RunAsync(app.Services, ["offender-review"], o, new StringWriter()));
        var report = o.ToString();
        Assert.Contains("nejasné záznamy z migrace 0.10.0", report);
        Assert.Contains(number, report);
        Assert.Contains("dvě slova", report);
        Assert.Contains("obsahuje číslice", report);
        Assert.Contains("více než dvě slova", report);
        foreach (var (text, _, _, _, unclear) in cases)
            if (unclear) Assert.Contains(seeded[Array.FindIndex(cases, x => x.Text == text)].CaseNumber, report);
        foreach (var name in new[] { "Novák", "Ukázkov", "Dvořák", "NOVÁK" })
            Assert.DoesNotContain(name, report);
        Assert.Equal(cases.Count(x => x.Unclear) + 1, report.Split('\n').Count(l => l.Contains('\t')) - 1);
        Assert.DoesNotContain(seeded[0].CaseNumber, report);   // jednoznačné se nevypisují
    }

    [Fact]
    public async Task Migrace_zpet_slozi_prestupce_do_jednoho_pole()
    {
        var owner = await app.CreateUserAsync("pcr.migrace.zpet", Roles.Pcr);
        var c = await app.SeedCaseAsync(owner);
        await MigrateAsync("20261215150348_Skartace");
        await using (var conn = new NpgsqlConnection(app.Db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT offender_info FROM cases WHERE id = @id", conn);
            cmd.Parameters.AddWithValue("id", c.Id);
            Assert.Equal($"Osoba {c.OffenderSurname}, nar. 1. 1. 1990", (string)(await cmd.ExecuteScalarAsync())!);
        }
        await MigrateAsync();
    }
}
