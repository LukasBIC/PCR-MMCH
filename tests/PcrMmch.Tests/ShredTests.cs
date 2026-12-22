using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

/// <summary>Pravidlo do 0.9.x (dopočet dat starých předání v migraci): den a měsíc odeslání v roce skartace.</summary>
public class LegacyShredDateRuleTests
{
    [Theory]
    [InlineData("2026-12-15T10:00:00+01:00", 2030, "2030-12-15")]
    [InlineData("2028-02-29T09:00:00+01:00", 2031, "2031-02-28")]   // 29. 2. → 28. 2.
    [InlineData("2028-02-29T09:00:00+01:00", 2032, "2032-02-29")]   // přestupný rok zůstává
    [InlineData("2026-12-31T23:30:00+00:00", 2030, "2030-01-01")]   // místní čas (Praha) je už 1. 1.
    public void Datum_skartace(string submitted, int year, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), AppTime.ShredDate(DateTimeOffset.Parse(submitted), year));
}

public class ShredDisplayTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Odeslani_ulozi_datum_a_zmena_MMCH_ho_nemeni_pro_PCR()
    {
        var (pcrUser, client, c) = await app.ReadyDraftAsync(files: 1);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        var saved = (await app.GetCaseAsync(c.Id))!;
        // Výchozí lhůta 3 roky od místního data odeslání.
        Assert.Equal(AppTime.ShredDateAfterYears(h.SubmittedAt, 3), saved.ShredDate);
        Assert.Equal(saved.ShredDate, saved.InitialShredDate);
        Assert.Equal(saved.ShredDate!.Value.Year, saved.ShredYear);
        var dateText = AppTime.FormatDate(saved.ShredDate);

        // Seznamy a detail PČR i MMCH.
        Assert.Contains(dateText, await client.GetStringAsync("/Pcr/Cases"));
        Assert.Contains(dateText, await client.GetStringAsync($"/Pcr/Cases/{c.Id}"));
        var mmchUser = await app.CreateUserAsync("mmch.datum", Roles.Mmch);
        var mmch = await app.LoggedInAsync(mmchUser);
        Assert.Contains(dateText, await mmch.GetStringAsync("/Mmch/Cases"));
        Assert.Contains(dateText, await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}"));

        // Změna data MMCH: platí nové datum, PČR dál vidí datum z protokolu.
        var newDate = saved.ShredDate.Value.AddYears(2).AddDays(10);
        await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>()
            .ChangeShredDateAsync(UploadClient.Principal(mmchUser, Roles.Mmch), c.Id, newDate, 0));
        var changed = (await app.GetCaseAsync(c.Id))!;
        Assert.Equal(newDate, changed.ShredDate);
        Assert.Equal(saved.InitialShredDate, changed.InitialShredDate);
        Assert.Contains(dateText, await client.GetStringAsync($"/Pcr/Cases/{c.Id}"));
        Assert.DoesNotContain(AppTime.FormatDate(newDate), await client.GetStringAsync($"/Pcr/Cases/{c.Id}"));
        Assert.Contains(AppTime.FormatDate(newDate), await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}"));
    }
}

/// <summary>Výchozí stav: SHRED_ENABLED=false → úloha jen vypisuje (dry-run), nic nemaže.</summary>
public class ShredDryRunTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Dry_run_nic_nemaze_a_zapise_beh()
    {
        var c = await app.SubmittedCaseAsync();
        var run = await app.WithScopeAsync(sp => sp.GetRequiredService<ShredJob>().RunAsync());
        Assert.True(run.DryRun);
        Assert.True(run.Due >= 1);
        Assert.Equal(0, run.Deleted);
        Assert.NotNull(await app.GetCaseAsync(c.Id));
        Assert.DoesNotContain(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.RetentionPurged);

        var (_, admin) = await app.AdminAsync();
        var html = await admin.GetStringAsync("/Admin/Retention");
        Assert.Contains("Dry-run", html);
        Assert.Contains("id=\"skartace-beh\"", html);
        Assert.DoesNotContain("zatím neproběhl", html);

        var o = new StringWriter();
        Assert.Equal(0, await CliCommands.RunAsync(app.Services, ["retention-report"], o, new StringWriter()));
        Assert.Contains("nic se nemaže", o.ToString());
    }
}

public class ShredJobTests(ShredAppFactory app) : IClassFixture<ShredAppFactory>
{
    private Task<ShredRun> RunAsync() => app.WithScopeAsync(sp => sp.GetRequiredService<ShredJob>().RunAsync());

    [Fact]
    public async Task Vymaze_cely_pripad_v_db_i_na_disku_a_ponecha_jen_audit()
    {
        var c = await app.SubmittedCaseAsync();
        var mmchUser = await app.CreateUserAsync("mmch.skart", Roles.Mmch);
        var mmch = UploadClient.Principal(mmchUser, Roles.Mmch);
        await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>().SaveInfoAsync(mmch, c.Id, "ESPIS-S1", "Syntetická poznámka", 0));
        // Více přestupců (0.14.0): skartace smaže všechny.
        await app.Db(db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO case_offenders (id, case_id, position, surname, given_name) VALUES (gen_random_uuid(), {0}, 1, 'Druhá', 'Osoba')", c.Id));
        Assert.Equal(2, await app.Db(db => db.Set<CaseOffender>().CountAsync(o => o.CaseId == c.Id)));
        var before = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.Attachments).Include(x => x.Handover).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        var files = before.Attachments.Select(a => a.StorageKey).Append(before.Handover!.ProtocolStorageKey)
            .Select(k => Path.Combine(app.StorageRoot, k)).ToList();
        Assert.All(files, f => Assert.True(File.Exists(f)));
        var future = await app.SubmittedCaseAsync(shredDate: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10));

        var run = await RunAsync();
        Assert.False(run.DryRun);
        Assert.Null(run.Error);
        Assert.True(run.Deleted >= 1);

        // Nic z případu nezůstalo.
        Assert.Null(await app.GetCaseAsync(c.Id));
        await app.Db(async db =>
        {
            Assert.False(await db.Handovers.AnyAsync(h => h.CaseId == c.Id));
            Assert.False(await db.Attachments.AnyAsync(a => a.CaseId == c.Id));
            Assert.False(await db.MmchCaseInfos.AnyAsync(i => i.CaseId == c.Id));
            Assert.False(await db.OutboxEmails.AnyAsync(m => m.CaseId == c.Id));
            Assert.False(await db.Set<CaseOffender>().AnyAsync(o => o.CaseId == c.Id));
            return 0;
        });
        Assert.All(files, f => Assert.False(File.Exists(f)));

        // Audit: jediný záznam o skartaci, bez osobních údajů; starší záznamy zůstávají.
        var events = await app.AuditForCaseAsync(c.Id);
        var ev = Assert.Single(events, e => e.Action == AuditService.Actions.RetentionPurged);
        Assert.Contains(before.Handover.Number, ev.Detail);
        Assert.Contains(c.CaseNumber, ev.Detail);
        Assert.Contains(AppTime.FormatDate(before.ShredDate), ev.Detail);
        Assert.DoesNotContain(c.OffenderName, ev.Detail);
        Assert.DoesNotContain(c.Title, ev.Detail);
        Assert.Equal(ShredJob.SystemUser, ev.UserName);
        Assert.Contains(events, e => e.Action == AuditService.Actions.CaseSubmitted);

        // Případ s termínem v budoucnu zůstává.
        Assert.NotNull(await app.GetCaseAsync(future.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await (await app.LoggedInAsync(mmchUser)).GetAsync($"/Mmch/Cases/{c.Id}")).StatusCode);
    }

    [Fact]
    public async Task Pozastaveny_ani_neprevzaty_pripad_se_nemaze_a_hlasi_se()
    {
        var held = await app.SubmittedCaseAsync();
        await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().SetHoldAsync(held.Id, true, "Syntetický důvod"));
        var notReceived = await app.SubmittedCaseAsync(received: false);

        var run = await RunAsync();
        Assert.True(run.Held >= 1);
        Assert.True(run.BlockedNotReceived >= 1);
        Assert.NotNull(await app.GetCaseAsync(held.Id));
        Assert.NotNull(await app.GetCaseAsync(notReceived.Id));

        // Přehled MMCH upozorní na nepřevzaté po termínu, stránka K výmazu je ukáže se stavem.
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync("mmch.blok", Roles.Mmch));
        Assert.Contains("id=\"skartace-neprevzate\"", await mmch.GetStringAsync("/"));
        var list = await mmch.GetStringAsync("/Mmch/Skartace");
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == notReceived.Id).Select(h => h.Number).SingleAsync());
        Assert.Contains(number, list);
        Assert.Contains("výmaz se neprovede", list);
        Assert.Contains("Skartace pozastavena", list);
    }

    [Fact]
    public async Task Tydenni_souhrn_jednou_bez_osobnich_udaju()
    {
        var soon = await app.SubmittedCaseAsync(received: false, shredDate: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20));
        var first = await RunAsync();
        var second = await RunAsync();
        Assert.False(second.DigestQueued); // jednou za týden
        var digests = await app.Db(db => db.OutboxEmails.AsNoTracking().Where(m => m.Kind == OutboxKind.ShredDigest).ToListAsync());
        Assert.NotEmpty(digests);
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == soon.Id).Select(h => h.Number).SingleAsync());
        var mail = Assert.Single(digests, m => m.Body.Contains(number));
        Assert.DoesNotContain(soon.OffenderName, mail.Body);
        Assert.DoesNotContain(soon.Title, mail.Body);
        Assert.Contains("K výmazu", mail.Body);
        Assert.Contains("mmch-skartace@example.invalid", mail.To);
        Assert.True(first.DigestQueued || digests.Count > 0);
    }

    [Fact]
    public async Task K_vymazu_respektuje_skupiny_MMCH()
    {
        var c = await app.SubmittedCaseAsync(shredDate: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5));
        await app.Db(db => db.Cases.Where(x => x.Id == c.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.OffenseKind, OffenseKind.Traffic)));
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.Number).SingleAsync());
        var traffic = await app.LoggedInAsync(await app.CreateUserAsync("mmch.dopr", Roles.Mmch, groups: MmchGroups.Traffic));
        var general = await app.LoggedInAsync(await app.CreateUserAsync("mmch.obec", Roles.Mmch, groups: MmchGroups.General));
        Assert.Contains(number, await traffic.GetStringAsync("/Mmch/Skartace"));
        Assert.DoesNotContain(number, await general.GetStringAsync("/Mmch/Skartace"));
        var pcr = await app.LoggedInAsync(await app.CreateUserAsync("pcr.skart", Roles.Pcr));
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.GetAsync("/Mmch/Skartace")).StatusCode);
    }

    [Fact]
    public async Task Bezna_aplikacni_operace_nesmi_smazat_odeslany_pripad()
    {
        var c = await app.SubmittedCaseAsync();
        await using var conn = new NpgsqlConnection(app.Db.ConnectionString);
        await conn.OpenAsync();
        foreach (var sql in new[] { "DELETE FROM attachments WHERE case_id = @id", "DELETE FROM handovers WHERE case_id = @id", "DELETE FROM cases WHERE id = @id" })
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", c.Id);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("skartační", ex.MessageText);
        }
        Assert.NotNull(await app.GetCaseAsync(c.Id));
    }
}

/// <summary>Migrace Skartace dopočítá datum u stávajících případů (vlastní databáze – migruje se dolů a zpět).</summary>
public class ShredBackfillTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Migrace_dopocita_datum_vcetne_upraveneho_roku()
    {
        var plain = await app.SubmittedCaseAsync(shredYear: 2031);
        var changed = await app.SubmittedCaseAsync(shredYear: 2031);
        var mmch = await app.CreateUserAsync("mmch.backfill", Roles.Mmch);
        await app.Db(db =>
        {
            db.MmchCaseInfos.Add(new MmchCaseInfo { CaseId = changed.Id, ShredYearOverride = 2035, UpdatedAt = DateTimeOffset.UtcNow, UpdatedById = mmch.Id });
            return db.SaveChangesAsync();
        });

        await app.Db(async db =>
        {
            var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
            await migrator.MigrateAsync("20261215120329_OffenseKind");
            await migrator.MigrateAsync();
            return 0;
        });

        foreach (var (c, year) in new[] { (plain, 2031), (changed, 2035) })
        {
            var submittedAt = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.SubmittedAt).SingleAsync());
            Assert.Equal(AppTime.ShredDate(submittedAt, year), (await app.GetCaseAsync(c.Id))!.ShredDate);
        }
    }
}
