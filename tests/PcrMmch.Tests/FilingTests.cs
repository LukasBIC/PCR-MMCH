using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Tests;

/// <summary>Podatelna s limitem přílohy 1 MB (Pickup).</summary>
public class FilingLimitAppFactory : MailPickupAppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>(base.ExtraSettings)
    {
        ["Filing:MaxAttachmentMb"] = "1",
    };
}

public static class FilingHelpers
{
    public const string Address = "podatelna-test@example.invalid";

    /// <summary>Nastavení podatelny přes administraci (formulář, antiforgery).</summary>
    public static async Task<HttpResponseMessage> SetFilingAsync(this HttpClient admin, bool enabled, string address) =>
        await admin.PostFormAsync("/Admin/Settings?handler=Filing", new()
        {
            ["FilingEnabled"] = enabled ? "true" : "false", ["FilingAddress"] = address,
        }, tokenFrom: "/Admin/Settings");

    public static Task<int> ProcessAsync(this AppFactory app) =>
        app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());

    /// <summary>Doručené zprávy (Pickup → .eml) pro danou adresu.</summary>
    public static List<MimeMessage> Delivered(this AppFactory app, string to)
    {
        var dir = Path.Combine(app.StorageRoot, "maildrop");
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.eml").Select(f => MimeMessage.Load(f))
            .Where(m => m.To.Mailboxes.Any(x => x.Address == to)).ToList();
    }

    public static Task<List<AuditEvent>> FilingAuditAsync(this AppFactory app) =>
        app.Db(db => db.AuditEvents.AsNoTracking().Where(e => e.Action.StartsWith("filing.")).OrderBy(e => e.Id).ToListAsync());
}

/// <summary>
/// Podatelna (0.13.0): zapečetěný PDF protokol e-mailem do spisové služby. Výchozí stav vypnuto, nastavení v DB s auditem,
/// odeslání přes outbox, bez videí, testovací e-mail. Jen syntetická data a adresy example.invalid.
/// </summary>
public class FilingTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    [Fact]
    public async Task Vychozi_stav_vypnuto_nic_neodejde_a_zpetne_se_nedoposila()
    {
        var s = await app.WithScopeAsync(sp => sp.GetRequiredService<FilingService>().GetAsync());
        Assert.False(s.Enabled);
        Assert.Equal("podatelna@chomutov.cz", s.Address);
        Assert.False(await app.Db(db => db.AppSettings.AnyAsync()));      // migrace nic nezakládá

        var (_, admin) = await app.AdminAsync();
        await admin.SetFilingAsync(false, FilingHelpers.Address + ".off");
        var (_, client, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        await app.ProcessAsync();
        Assert.False(await app.Db(db => db.OutboxEmails.AnyAsync(m => m.CaseId == c.Id && m.Kind == OutboxKind.Filing)));
        Assert.Empty(app.Delivered(FilingHelpers.Address + ".off"));

        // Zapnutí později případ odeslaný při vypnutí nedoposílá.
        await admin.SetFilingAsync(true, FilingHelpers.Address + ".off");
        await app.ProcessAsync();
        Assert.False(await app.Db(db => db.OutboxEmails.AnyAsync(m => m.CaseId == c.Id && m.Kind == OutboxKind.Filing)));
        await admin.SetFilingAsync(false, FilingHelpers.Address + ".off");

        var (_, mmch) = await app.MmchWithGroupsAsync(MmchGroups.Traffic | MmchGroups.General);
        var detail = WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}"));
        Assert.Contains("Protokol se do podatelny neodesílal", detail);
    }

    [Fact]
    public async Task Zapnuto_odejde_jen_zapecetene_PDF_s_PRE_cislem_a_CJ_s_auditem()
    {
        var (adminUser, admin) = await app.AdminAsync();
        var before = await app.WithScopeAsync(sp => sp.GetRequiredService<FilingService>().GetAsync());
        await admin.SetFilingAsync(false, before.Address == FilingHelpers.Address ? FilingHelpers.Address + ".pred" : before.Address);
        before = await app.WithScopeAsync(sp => sp.GetRequiredService<FilingService>().GetAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await admin.SetFilingAsync(true, FilingHelpers.Address)).StatusCode);
        var change = (await app.FilingAuditAsync()).Last(e => e.Action == AuditService.Actions.FilingSettingsChanged);
        Assert.Equal(adminUser.UserName, change.UserName);
        Assert.Contains("odesílání: vypnuto → zapnuto", change.Detail);
        Assert.Contains($"adresa: {before.Address} → {FilingHelpers.Address}", change.Detail);

        var (_, client, c) = await app.ReadyDraftAsync(files: 2);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.FilingQueued);

        await app.ProcessAsync();
        var mail = Assert.Single(app.Delivered(FilingHelpers.Address), m => m.Subject.Contains(h.Number));
        Assert.Equal($"Předávací protokol {h.Number} – ČJ {c.CaseNumber}", mail.Subject);
        Assert.Contains(h.Number, mail.TextBody);
        var att = Assert.Single(mail.Attachments.OfType<MimePart>());     // jen PDF, žádné video ani ZIP
        Assert.Equal("application/pdf", att.ContentType.MimeType);
        Assert.Equal($"{h.Number}.pdf", att.FileName);
        using var ms = new MemoryStream();
        await att.Content.DecodeToAsync(ms);
        Assert.Equal(h.ProtocolSha256, Convert.ToHexStringLower(SHA256.HashData(ms.ToArray())));  // přesně uložený (zapečetěný) protokol

        var sent = (await app.AuditForCaseAsync(c.Id)).Single(e => e.Action == AuditService.Actions.FilingSent);
        Assert.Contains(FilingHelpers.Address, sent.Detail);
        Assert.Equal("system", sent.UserName);

        // Detail MMCH ukazuje výsledek; administrátor vidí zprávu bez ČJ.
        var (_, mmch) = await app.MmchWithGroupsAsync(MmchGroups.Traffic | MmchGroups.General);
        var detail = WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}"));
        Assert.Contains("id=\"podatelna-stav\"", detail);
        Assert.Contains("Odesláno", detail);
        Assert.Contains(FilingHelpers.Address, detail);
        foreach (var page in new[] { "/Admin/Outbox", "/Admin/Settings" })
        {
            var html = WebUtility.HtmlDecode(await admin.GetStringAsync(page));
            Assert.Contains(h.Number, html);
            Assert.DoesNotContain(c.CaseNumber, html);
        }

        await admin.SetFilingAsync(false, FilingHelpers.Address);
    }

    [Fact]
    public async Task Testovaci_email_s_testovacim_PDF_i_pri_vypnutem_odesilani()
    {
        var (_, admin) = await app.AdminAsync();
        await admin.SetFilingAsync(false, FilingHelpers.Address + ".test");
        var res = await admin.PostFormAsync("/Admin/Settings?handler=Test", [], tokenFrom: "/Admin/Settings");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        await app.ProcessAsync();

        var mail = Assert.Single(app.Delivered(FilingHelpers.Address + ".test"));
        Assert.StartsWith("TEST – ", mail.Subject);
        Assert.Contains("TEST – NEZAKLÁDAT DO SPISOVÉ SLUŽBY", mail.TextBody);
        var att = Assert.Single(mail.Attachments.OfType<MimePart>());
        Assert.Equal("application/pdf", att.ContentType.MimeType);
        using var ms = new MemoryStream();
        await att.Content.DecodeToAsync(ms);
        ms.Position = 0;
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(ms);
        Assert.Contains("TEST", string.Join(" ", pdf.GetPages().Select(p => p.Text)));

        var audit = await app.FilingAuditAsync();
        Assert.Contains(audit, e => e.Action == AuditService.Actions.FilingTestQueued && e.Detail!.Contains(".test"));
        Assert.Contains(audit, e => e.Action == AuditService.Actions.FilingSent && e.Detail!.Contains("testovací e-mail"));
    }

    [Fact]
    public async Task Neplatna_adresa_se_neulozi_a_beze_zmeny_se_neaudituje()
    {
        var (_, admin) = await app.AdminAsync();
        await admin.SetFilingAsync(false, FilingHelpers.Address + ".valid");
        var before = (await app.FilingAuditAsync()).Count;
        foreach (var bad in new[] { "", "bez-zavinace", "a@b.cz, c@d.cz", "Jméno <a@b.cz>", "a@localhost" })
        {
            var r = await admin.SetFilingAsync(true, bad);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }
        await admin.SetFilingAsync(false, FilingHelpers.Address + ".valid");   // beze změny
        Assert.Equal(before, (await app.FilingAuditAsync()).Count);
        var s = await app.WithScopeAsync(sp => sp.GetRequiredService<FilingService>().GetAsync());
        Assert.False(s.Enabled);
    }

    [Fact]
    public async Task Pcr_ani_Mmch_nemeni_nastaveni_podatelny()
    {
        var (_, client, _) = await app.ReadyDraftAsync();
        var (_, mmch) = await app.MmchWithGroupsAsync(MmchGroups.Traffic);
        foreach (var cl in new[] { client, mmch })
            Assert.NotEqual(HttpStatusCode.OK, (await cl.GetAsync("/Admin/Settings")).StatusCode);
    }
}

public class FilingLimitTests(FilingLimitAppFactory app) : IClassFixture<FilingLimitAppFactory>
{
    [Fact]
    public async Task Protokol_nad_limit_prilohy_selze_hned_bez_opakovani()
    {
        var (_, admin) = await app.AdminAsync();
        await admin.SetFilingAsync(true, FilingHelpers.Address);
        var (_, client, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        // Simulace velkého protokolu (2 MB > limit 1 MB).
        var key = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.ProtocolStorageKey).SingleAsync());
        var path = Path.Combine(app.StorageRoot, key);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.WriteAllBytesAsync(path, new byte[2 * 1024 * 1024]);

        await app.ProcessAsync();
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id && m.Kind == OutboxKind.Filing));
        Assert.Equal(OutboxStatus.Failed, mail.Status);
        Assert.Equal(1, mail.Attempts);
        Assert.Contains("limit přílohy je 1 MB", mail.LastError);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.FilingFailed && !e.Success);
        Assert.Empty(app.Delivered(FilingHelpers.Address));
    }

    [Fact]
    public async Task Zmeneny_protokol_se_neodesle()
    {
        var (_, admin) = await app.AdminAsync();
        await admin.SetFilingAsync(true, FilingHelpers.Address + ".sha");
        var (_, client, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var key = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.ProtocolStorageKey).SingleAsync());
        var path = Path.Combine(app.StorageRoot, key);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.AppendAllTextAsync(path, "%zmena");

        await app.ProcessAsync();
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id && m.Kind == OutboxKind.Filing));
        Assert.Equal(OutboxStatus.Failed, mail.Status);
        Assert.Contains("SHA-256", mail.LastError);
        Assert.Empty(app.Delivered(FilingHelpers.Address + ".sha"));
    }
}

public class FilingSmtpDownTests(SmtpDownAppFactory app) : IClassFixture<SmtpDownAppFactory>
{
    [Fact]
    public async Task Vypadek_SMTP_neblokuje_odeslani_opakuje_se_a_vysledek_je_v_auditu_i_detailu()
    {
        var (_, admin) = await app.AdminAsync();
        await admin.SetFilingAsync(true, FilingHelpers.Address);
        var (_, client, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        Assert.Equal(CaseStatus.Submitted, (await app.GetCaseAsync(c.Id))!.Status);

        await app.ProcessAsync();
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id && m.Kind == OutboxKind.Filing));
        Assert.Equal(OutboxStatus.Pending, mail.Status);
        Assert.Equal(1, mail.Attempts);
        Assert.True(mail.NextAttemptAt > DateTimeOffset.UtcNow);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.FilingAttemptFailed && !e.Success);

        var (_, mmch) = await app.MmchWithGroupsAsync(MmchGroups.Traffic | MmchGroups.General);
        Assert.Contains("Čeká na odeslání", WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}")));

        // Poslední pokus → Selhalo, audit a chyba v detailu MMCH.
        var max = await app.WithScopeAsync(sp => Task.FromResult(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PcrMmch.Web.Infrastructure.NotificationOptions>>().Value.MaxAttempts));
        await app.Db(db => db.OutboxEmails.Where(m => m.Id == mail.Id).ExecuteUpdateAsync(x => x
            .SetProperty(m => m.Attempts, max - 1).SetProperty(m => m.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await app.ProcessAsync();
        Assert.Equal(OutboxStatus.Failed, await app.Db(db => db.OutboxEmails.Where(m => m.Id == mail.Id).Select(m => m.Status).SingleAsync()));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.FilingFailed);
        Assert.Contains("Chyba odeslání", WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}")));
    }
}
