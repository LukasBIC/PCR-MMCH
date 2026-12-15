using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Tests;

/// <summary>
/// Odkaz v avízu o předání se skládá až při odeslání z aktuální veřejné adresy (Notifications:PublicBaseUrl),
/// ne při vzniku avíza. Avízo vzniklé před změnou adresy (nebo uložené starší verzí s odkazem v textu)
/// se po opětovném zařazení odešle s novou adresou.
/// </summary>
public class AvizoOdkazTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    private const string NewBase = "https://pcr-mmch.example.invalid";

    private async Task<MimeKit.MimeMessage> DeliverAsync(OutboxEmail mail)
    {
        await app.Db(db => { db.OutboxEmails.Add(mail); return db.SaveChangesAsync(); });
        await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());
        Assert.Equal(OutboxStatus.Sent, await app.Db(db => db.OutboxEmails.Where(m => m.Id == mail.Id).Select(m => m.Status).SingleAsync()));
        return Directory.GetFiles(Path.Combine(app.StorageRoot, "maildrop"), "*.eml")
            .Select(f => MimeKit.MimeMessage.Load(f)).Single(m => m.Subject.Contains(mail.Subject));
    }

    private static OutboxEmail Mail(Guid caseId, string body, OutboxStatus status = OutboxStatus.Pending) => new()
    {
        Id = Guid.NewGuid(),
        Kind = OutboxKind.Handover,
        CreatedAt = DateTimeOffset.UtcNow.AddDays(-1),
        To = "mmch-avizo@example.invalid",
        Subject = $"Nové předání videozáznamu PRE-SYNT-{Guid.NewGuid():N}"[..48],
        Body = body,
        Status = status,
        NextAttemptAt = DateTimeOffset.UtcNow,
        CaseId = caseId,
    };

    [Fact]
    public async Task Starsi_avizo_s_odkazem_na_starou_adresu_se_odesle_s_aktualni_adresou()
    {
        var c = await app.SubmittedCaseAsync();
        var body = $"""
            Dobrý den,

            Číslo předání: PRE-SYNT
            {OutboxService.LinkLinePrefix}https://stara-adresa.example.invalid/Mmch/Cases/{c.Id}

            Zpráva neobsahuje osobní údaje ani videozáznamy.
            """;
        var eml = await DeliverAsync(Mail(c.Id, body));
        Assert.Contains($"{OutboxService.LinkLinePrefix}{NewBase}/Mmch/Cases/{c.Id}", eml.TextBody);
        Assert.DoesNotContain("stara-adresa", eml.TextBody);
        Assert.Contains("Zpráva neobsahuje osobní údaje", eml.TextBody);   // zbytek textu beze změny
    }

    [Fact]
    public async Task Selhane_avizo_po_opetovnem_zarazeni_dostane_aktualni_odkaz()
    {
        var c = await app.SubmittedCaseAsync();
        var mail = Mail(c.Id, $"Text\n{OutboxService.LinkLinePrefix}{OutboxService.LinkPlaceholder}\nKonec", OutboxStatus.Failed);
        await app.Db(db => { db.OutboxEmails.Add(mail); return db.SaveChangesAsync(); });
        Assert.True(await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().RetryAsync(mail.Id)));
        await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());
        var eml = Directory.GetFiles(Path.Combine(app.StorageRoot, "maildrop"), "*.eml")
            .Select(f => MimeKit.MimeMessage.Load(f)).Single(m => m.Subject.Contains(mail.Subject));
        Assert.Contains($"{OutboxService.LinkLinePrefix}{NewBase}/Mmch/Cases/{c.Id}", eml.TextBody);
        Assert.Contains("Konec", eml.TextBody);
    }

    [Fact]
    public void Bezpecnostni_avizo_se_neprepisuje()
    {
        var body = $"{OutboxService.LinkLinePrefix}nic";
        var text = app.Services.CreateScope().ServiceProvider.GetRequiredService<OutboxService>()
            .BodyForSending(new OutboxEmail { Kind = OutboxKind.Security, Body = body, CaseId = Guid.NewGuid() });
        Assert.Equal(body, text);
    }
}
