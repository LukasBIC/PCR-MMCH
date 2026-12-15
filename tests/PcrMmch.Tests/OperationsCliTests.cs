using Microsoft.EntityFrameworkCore;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>Provozní příkazy verify-storage a retention-report (vlastní databáze a úložiště).</summary>
public class OperationsCliTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await CliCommands.RunAsync(app.Services, args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task Verify_storage_najde_chybejici_zmeneny_a_osireli_soubor()
    {
        var a = await app.SubmittedCaseAsync();
        var b = await app.SubmittedCaseAsync();

        var ok = await RunAsync("verify-storage");
        Assert.True(ok.Code == 0, ok.Out);
        var videos = await app.Db(db => db.Attachments.CountAsync(x => x.Status == AttachmentStatus.Complete));
        var protocols = await app.Db(db => db.Handovers.CountAsync());
        Assert.Contains($"Zkontrolováno videí: {videos}, protokolů: {protocols}", ok.Out);
        Assert.Contains("V pořádku.", ok.Out);

        var attA = await app.Db(db => db.Attachments.AsNoTracking().Where(x => x.CaseId == a.Id).OrderBy(x => x.CreatedAt).ToListAsync());
        var attB = await app.Db(db => db.Attachments.AsNoTracking().Where(x => x.CaseId == b.Id).FirstAsync());
        // Změna obsahu se stejnou velikostí → odhalí jen SHA-256.
        var path0 = Path.Combine(app.StorageRoot, attA[0].StorageKey);
        var bytes = await File.ReadAllBytesAsync(path0);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(path0, bytes);
        File.Delete(Path.Combine(app.StorageRoot, attB.StorageKey));
        await File.WriteAllTextAsync(Path.Combine(app.StorageRoot, "files", "podvrzeny-soubor"), "x");

        var bad = await RunAsync("verify-storage");
        Assert.Equal(6, bad.Code);
        Assert.Contains($"PROBLÉM sha256: attachment:{attA[0].Id}", bad.Out);
        Assert.Contains($"PROBLÉM missing: attachment:{attB.Id}", bad.Out);
        Assert.Contains("PROBLÉM orphan: files/podvrzeny-soubor", bad.Out);
        Assert.DoesNotContain("kamera_", bad.Out); // bez původních názvů souborů
        Assert.DoesNotContain(a.OffenderInfo, bad.Out);

        // Rychlá kontrola změnu obsahu nepozná, chybějící soubor ano.
        var quick = await RunAsync("verify-storage", "--quick");
        Assert.Equal(6, quick.Code);
        Assert.DoesNotContain("PROBLÉM sha256: attachment", quick.Out);
        Assert.Contains("PROBLÉM missing", quick.Out);
    }

    [Fact]
    public async Task Retention_report_je_dry_run()
    {
        var c = await app.SubmittedCaseAsync();
        var r = await RunAsync("retention-report");
        Assert.Equal(0, r.Code);
        Assert.Contains("Jen výpis – nic se nemaže", r.Out);
        Assert.Contains("Dry-run", r.Out);
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.Number).SingleAsync());
        Assert.Contains(number, r.Out);
        Assert.DoesNotContain(c.OffenderInfo, r.Out);
        Assert.NotNull(await app.GetCaseAsync(c.Id));
    }
}
