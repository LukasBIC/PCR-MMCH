using Microsoft.EntityFrameworkCore;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

/// <summary>
/// Příkaz purge-test-cases (0.10.1): jednorázové odstranění testovacích případů cestou skartace. Běží s oddělenými
/// DB rolemi jako produkce (aplikační + skartační role); jen syntetická data.
/// </summary>
public static class PurgeTestCasesHelpers
{
    public static async Task<(int Code, string Out, string Err)> PurgeAsync(this AppFactory app, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await CliCommands.RunAsync(app.Services, ["purge-test-cases", .. args], o, e);
        return (code, o.ToString(), e.ToString());
    }

    public static Task<string> NumberAsync(this AppFactory app, Guid caseId) =>
        app.Db(db => db.Handovers.Where(h => h.CaseId == caseId).Select(h => h.Number).SingleAsync());

    /// <summary>Úložné klíče všech souborů případu (videa, protokol, potvrzení).</summary>
    public static async Task<List<string>> FilesAsync(this AppFactory app, Guid caseId)
    {
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == caseId));
        var keys = await app.Db(db => db.Attachments.Where(a => a.CaseId == caseId).Select(a => a.StorageKey).ToListAsync());
        keys.Add(h.ProtocolStorageKey);
        if (h.ReceiptStorageKey is not null) keys.Add(h.ReceiptStorageKey);
        return keys.Select(k => Path.Combine(app.StorageRoot, k)).ToList();
    }
}

public class PurgeTestCasesTests(SeparateDbRoleAppFactory app) : IClassFixture<SeparateDbRoleAppFactory>
{
    [Theory]
    [InlineData(new string[0], "Chybí --ids")]
    [InlineData(new[] { "--ids" }, "Chybí --ids")]
    [InlineData(new[] { "--ids", "vše" }, "Neplatné číslo předání: VŠE")]
    [InlineData(new[] { "--ids", "*" }, "Neplatné číslo předání")]
    [InlineData(new[] { "--ids", "PRE-2026-%" }, "Neplatné číslo předání")]
    [InlineData(new[] { "--ids", "PRE-2026-000001", "--all" }, "Neznámý parametr: --all")]
    [InlineData(new[] { "--ids", "PRE-2026-1" }, "Neplatné číslo předání")]
    public async Task Bez_platneho_vyctu_cisel_nic_nedela(string[] args, string error)
    {
        var c = await app.SubmittedCaseAsync();
        var (code, _, err) = await app.PurgeAsync([.. args, "--confirm"]);
        Assert.Equal(2, code);
        Assert.Contains(error, err);
        Assert.NotNull(await app.GetCaseAsync(c.Id));
    }

    [Fact]
    public async Task Dry_run_vypise_pocty_a_velikost_a_nic_nesmaze()
    {
        var c = await app.SubmittedCaseAsync();
        var number = await app.NumberAsync(c.Id);
        var files = await app.FilesAsync(c.Id);
        var bytes = files.Sum(f => new FileInfo(f).Length);

        var (code, o, _) = await app.PurgeAsync("--ids", number.ToLowerInvariant());   // velikost písmen nevadí
        Assert.Equal(0, code);
        Assert.Contains("DRY-RUN, nic se nemaže", o);
        Assert.Contains($"{number}\t{c.CaseNumber}\tpřevzato\t{files.Count}\t", o);
        Assert.Contains($"Celkem: 1 případů, {files.Count} souborů", o);
        Assert.DoesNotContain(c.OffenderSurname, o);                     // bez osobních údajů
        Assert.True(bytes > 0);
        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.NotNull(await app.GetCaseAsync(c.Id));
        Assert.DoesNotContain(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.TestCasePurged);
    }

    [Fact]
    public async Task Neexistujici_cislo_odmitne_cely_beh_i_s_confirm()
    {
        var c = await app.SubmittedCaseAsync();
        var number = await app.NumberAsync(c.Id);
        var (code, o, err) = await app.PurgeAsync("--ids", $"{number},PRE-1999-999999", "--confirm");
        Assert.Equal(4, code);
        Assert.Contains("NENALEZENO: PRE-1999-999999", o);
        Assert.Contains("nic se nesmazalo", err);
        Assert.NotNull(await app.GetCaseAsync(c.Id));
    }

    [Fact]
    public async Task Reset_cislovani_se_odmitne_kdyz_zustanou_jine_pripady_a_nic_se_nesmaze()
    {
        var c = await app.SubmittedCaseAsync();
        await app.SubmittedCaseAsync();                                   // jiný případ zůstává
        var number = await app.NumberAsync(c.Id);
        var (code, o, err) = await app.PurgeAsync("--ids", number, "--confirm", "--reset-numbering");
        Assert.Equal(4, code);
        Assert.Contains("Číslování předání: NELZE vrátit", o);
        Assert.Contains("Nic se nesmazalo", err);
        Assert.NotNull(await app.GetCaseAsync(c.Id));
    }

    [Fact]
    public async Task Confirm_smaze_vybrane_pripady_vcetne_souboru_evidence_historie_a_fronty_a_zapise_audit()
    {
        var a = await app.SubmittedCaseAsync(received: true);
        var b = await app.SubmittedCaseAsync(received: false);           // i nepřevzatý, pozastavený, před termínem
        var keep = await app.SubmittedCaseAsync();
        var mmch = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        await app.Db(db =>
        {
            db.MmchCaseInfos.Add(new MmchCaseInfo { CaseId = a.Id, EspisNumber = "ESPIS-TEST", UpdatedAt = DateTimeOffset.UtcNow, UpdatedById = mmch.Id });
            return db.SaveChangesAsync();
        });
        await app.Db(db => db.Cases.Where(x => x.Id == b.Id).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.RetentionHold, true).SetProperty(p => p.ShredDate, DateOnly.FromDateTime(DateTime.Today.AddYears(3)))));
        await app.Db(db =>
        {
            db.ShredYearChanges.Add(new ShredYearChange { CaseId = a.Id, OldYear = 2029, NewYear = 2030, OldDate = new(2029, 1, 1),
                NewDate = new(2030, 1, 1), ChangedAt = DateTimeOffset.UtcNow, ChangedById = mmch.Id });
            db.OutboxEmails.Add(new OutboxEmail { Id = Guid.NewGuid(), CaseId = a.Id, To = "x@example.invalid", Subject = "s", Body = "b",
                CreatedAt = DateTimeOffset.UtcNow, NextAttemptAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        await app.SeedLegacyReceiptAsync(a.Id);
        var numbers = new[] { await app.NumberAsync(a.Id), await app.NumberAsync(b.Id) };
        var files = (await app.FilesAsync(a.Id)).Concat(await app.FilesAsync(b.Id)).ToList();
        var keepFiles = await app.FilesAsync(keep.Id);
        Assert.Contains(files, f => f.Contains("receipts"));

        var (code, o, err) = await app.PurgeAsync("--ids", $"{numbers[0]}, {numbers[1]}", "--confirm");
        Assert.True(code == 0, err);
        Assert.Contains("OSTRÉ MAZÁNÍ", o);
        Assert.Contains($"Smazáno: {numbers[0]}", o);
        Assert.Contains($"Smazáno: {numbers[1]}", o);

        foreach (var id in new[] { a.Id, b.Id })
        {
            Assert.Null(await app.GetCaseAsync(id));
            Assert.False(await app.Db(db => db.Handovers.AnyAsync(h => h.CaseId == id)));
            Assert.False(await app.Db(db => db.Attachments.AnyAsync(x => x.CaseId == id)));
            Assert.False(await app.Db(db => db.MmchCaseInfos.AnyAsync(x => x.CaseId == id)));
            Assert.False(await app.Db(db => db.OutboxEmails.AnyAsync(x => x.CaseId == id)));
            Assert.False(await app.Db(db => db.ShredYearChanges.AnyAsync(x => x.CaseId == id)));
        }
        Assert.All(files, f => Assert.False(File.Exists(f), f));
        Assert.All(keepFiles, f => Assert.True(File.Exists(f)));
        Assert.NotNull(await app.GetCaseAsync(keep.Id));

        // Audit: zapsala ho skartační role, „Odstranění testovacího případu“ s číslem předání a ČJ, bez osobních údajů.
        var audit = await app.Db(db => db.AuditEvents.AsNoTracking().Where(e => e.Action == AuditService.Actions.TestCasePurged).ToListAsync());
        foreach (var (c, n) in new[] { (a, numbers[0]), (b, numbers[1]) })
        {
            var e = Assert.Single(audit, x => x.CaseId == c.Id);
            Assert.Equal(n, e.Target);
            Assert.Equal(ShredJob.TestPurgeUser, e.UserName);
            Assert.StartsWith("Odstranění testovacího případu", e.Detail);
            Assert.Contains($"číslo předání {n}; ČJ {c.CaseNumber}", e.Detail);
            Assert.DoesNotContain(c.OffenderSurname, e.Detail);
            Assert.DoesNotContain(c.Title, e.Detail);
        }
        Assert.Equal("Odstranění testovacího případu", PcrMmch.Web.Infrastructure.AuditDisplay.Label(AuditService.Actions.TestCasePurged));

        // Opakování: případy už neexistují → odmítnuto.
        Assert.Equal(4, (await app.PurgeAsync("--ids", numbers[0], "--confirm")).Code);
    }
}

/// <summary>Reset číslování potřebuje prázdnou databázi – vlastní instance.</summary>
public class PurgeTestCasesResetTests(SeparateDbRoleAppFactory app) : IClassFixture<SeparateDbRoleAppFactory>
{
    [Fact]
    public async Task Po_smazani_vsech_pripadu_vrati_cislovani_a_dalsi_predani_je_000001()
    {
        var cases = new[] { await app.SubmittedCaseAsync(), await app.SubmittedCaseAsync(received: false), await app.SubmittedCaseAsync() };
        var numbers = new List<string>();
        foreach (var c in cases) numbers.Add(await app.NumberAsync(c.Id));
        var year = PcrMmch.Web.Infrastructure.AppTime.ToLocal(DateTimeOffset.UtcNow).Year;
        Assert.Contains($"PRE-{year}-000003", numbers);

        // Dry-run s --reset-numbering ohlásí, že číslování půjde vrátit; nic nemění.
        var (dry, dryOut, _) = await app.PurgeAsync("--ids", string.Join(",", numbers), "--reset-numbering");
        Assert.Equal(0, dry);
        Assert.Contains("po odstranění se vrátí na začátek", dryOut);
        Assert.Contains("Případů v databázi: 3, po odstranění zůstane: 0.", dryOut);
        Assert.Equal(3, await app.Db(db => db.Cases.CountAsync()));

        var (code, o, err) = await app.PurgeAsync("--ids", string.Join(",", numbers), "--confirm", "--reset-numbering");
        Assert.True(code == 0, err);
        Assert.Contains("Číslování předání vráceno na začátek.", o);
        Assert.Equal(0, await app.Db(db => db.Cases.CountAsync()));
        var reset = await app.Db(db => db.AuditEvents.AsNoTracking().SingleAsync(e => e.Action == AuditService.Actions.NumberingReset));
        Assert.Equal(ShredJob.TestPurgeUser, reset.UserName);
        Assert.Contains("dosud poslední pořadové číslo 3", reset.Detail);
        Assert.Contains($"další předání PRE-{year}-000001", reset.Detail);

        // První ostrý případ po resetu dostane PRE-rrrr-000001 (odeslání přes aplikační roli).
        var first = await app.SubmittedCaseAsync();
        Assert.Equal($"PRE-{year}-000001", await app.NumberAsync(first.Id));

        // Aplikační role sekvenci vrátit nesmí (právo UPDATE má jen skartační role).
        await using var conn = new NpgsqlConnection(app.AppConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT setval('handover_number_seq', 1, false)", conn);
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync())).SqlState);
    }
}
