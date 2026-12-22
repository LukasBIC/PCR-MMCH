using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;
using PcrMmch.Web.Services.Mail;
using UglyToad.PdfPig;

namespace PcrMmch.Tests;

public static class SubmissionHelpers
{
    public static async Task<(AppUser User, HttpClient Client, Case Case)> ReadyDraftAsync(this AppFactory app, int files = 1)
    {
        var user = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var client = await app.LoggedInAsync(user);
        for (var i = 1; i <= files; i++)
            Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, $"kamera_{i}.mp4", FakeVideo.Mp4(200_000 + i))).StatusCode);
        return (user, client, c);
    }

    public static Task<HttpResponseMessage> SubmitAsync(this HttpClient client, Guid caseId, bool confirm = true) =>
        client.PostFormAsync($"/Pcr/Cases/{caseId}/Review", confirm ? new() { ["Confirm"] = "true" } : new());

    public static Task<T> Db<T>(this AppFactory app, Func<AppDbContext, Task<T>> f) =>
        app.WithScopeAsync(sp => f(sp.GetRequiredService<AppDbContext>()));
}

public class SubmissionTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    [Fact]
    public async Task Odeslani_vytvori_predani_snimek_protokol_a_avizo_bez_osobnich_udaju()
    {
        var (user, client, c) = await app.ReadyDraftAsync(files: 2);
        var res = await client.SubmitAsync(c.Id);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal($"/Pcr/Cases/{c.Id}", res.Headers.Location!.OriginalString);

        var saved = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.Attachments).Include(x => x.Handover).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        Assert.Equal(CaseStatus.Submitted, saved.Status);
        var h = saved.Handover!;
        Assert.Matches(@"^PRE-\d{4}-\d{6}$", h.Number);
        Assert.Equal(user.Id, h.SubmittedById);

        // Neměnný snímek obsahuje vše předané včetně SHA-256.
        var snap = HandoverSnapshot.FromJson(h.SnapshotJson);
        Assert.Equal(h.Number, snap.HandoverNumber);
        Assert.Equal(c.OffenderName, snap.Case.OffenderInfo);
        Assert.Equal(c.CaseNumber, snap.Case.CaseNumber);
        Assert.Equal(2, snap.Attachments.Count);
        foreach (var a in saved.Attachments)
            Assert.Contains(snap.Attachments, s => s.Sha256 == a.Sha256 && s.SizeBytes == a.SizeBytes && s.OriginalFileName == a.OriginalFileName);

        // PDF protokol: existuje, odpovídá uloženému SHA-256, je jen pro čtení a je to platné PDF.
        var pdfPath = Path.Combine(app.StorageRoot, h.ProtocolStorageKey);
        var pdf = await File.ReadAllBytesAsync(pdfPath);
        Assert.Equal(h.ProtocolSha256, Convert.ToHexStringLower(SHA256.HashData(pdf)));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.GroupRead, File.GetUnixFileMode(pdfPath));
        using (var doc = PdfDocument.Open(pdf))
        {
            Assert.True(doc.NumberOfPages >= 1);
            Assert.Contains(h.Number, doc.Information.Title);
            var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains("Předávací protokol videozáznamů", text);
            Assert.Contains(h.Number, text);
            Assert.Contains(c.OffenderName, text);
            foreach (var a in saved.Attachments)
                Assert.Contains(a.Sha256, Pdf.Flat(text)); // tiskne se po 8 znacích a může se zalomit
            Assert.Contains($"strana 1 / {doc.NumberOfPages}", text);
        }

        // Avízo: doručeno (Pickup → .eml), bez ČJ, názvu, přestupce a souborů.
        await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());
        // Skupiny nemají uživatele s e-mailem → záložní adresy z konfigurace; každá adresa vlastní e-mail (0.11.0).
        var mails = await app.Db(db => db.OutboxEmails.AsNoTracking().Where(m => m.CaseId == c.Id).OrderBy(m => m.To).ToListAsync());
        Assert.Equal(["mmch-avizo@example.invalid", "mmch-druhy@example.invalid"], mails.Select(m => m.To));
        Assert.All(mails, m => Assert.Equal(OutboxStatus.Sent, m.Status));
        Assert.All(mails, m => Assert.Null(m.RecipientUserId));
        var mail = mails[0];
        var emls = Directory.GetFiles(Path.Combine(app.StorageRoot, "maildrop"), "*.eml")
            .Select(File.ReadAllText).Where(t => t.Contains(h.Number)).ToList();
        Assert.Equal(2, emls.Count);
        var eml = string.Join("\n", emls);
        Assert.Contains("Počet videozáznamů: 2", mail.Body);
        // Odkaz se skládá až při odeslání: v uložené zprávě je zástupný text, v doručeném e-mailu odkaz.
        Assert.Contains(OutboxService.LinkPlaceholder, mail.Body);
        Assert.DoesNotContain("/Mmch/Cases/", mail.Body);
        var delivered = Directory.GetFiles(Path.Combine(app.StorageRoot, "maildrop"), "*.eml")
            .Select(f => MimeKit.MimeMessage.Load(f)).First(m => m.Subject.Contains(h.Number));
        Assert.Contains($"Detail předání (po přihlášení): https://pcr-mmch.example.invalid/Mmch/Cases/{c.Id}", delivered.TextBody);
        Assert.DoesNotContain(OutboxService.LinkPlaceholder, delivered.TextBody);
        Assert.Contains("mmch-avizo@example.invalid", eml);
        Assert.Contains("mmch-druhy@example.invalid", eml);
        foreach (var secret in new[] { c.OffenderName, c.CaseNumber, c.Title, "kamera_1.mp4" })
        {
            Assert.DoesNotContain(secret, mail.Body);
            Assert.DoesNotContain(secret, mail.Subject);
        }
        Assert.DoesNotContain("Content-Disposition: attachment", eml);

        var audit = await app.AuditForCaseAsync(c.Id);
        Assert.Contains(audit, a => a.Action == AuditService.Actions.CaseSubmitted && a.Target == h.Number);

        // Detail a stažení protokolu přes kontrolovaný endpoint.
        var detail = await client.GetStringAsync($"/Pcr/Cases/{c.Id}");
        Assert.Contains(h.Number, detail);
        Assert.Contains("Případ byl odeslán", detail);
        var dl = await client.GetAsync($"/Pcr/Cases/{c.Id}?handler=Protocol");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
        Assert.Equal("application/pdf", dl.Content.Headers.ContentType!.MediaType);
        Assert.Equal(pdf, await dl.Content.ReadAsByteArrayAsync());
        Assert.Contains(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.ProtocolDownloaded);
    }

    [Fact]
    public async Task Bez_potvrzeni_se_neodesle()
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        var res = await client.SubmitAsync(c.Id, confirm: false);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("potvrďte správnost", await res.Content.ReadAsStringAsync());
        Assert.Equal(CaseStatus.Draft, (await app.GetCaseAsync(c.Id))!.Status);
    }

    [Fact]
    public async Task Nepripraveny_pripad_se_neodesle()
    {
        var user = await app.CreateUserAsync("notready.pcr", Roles.Pcr);
        var client = await app.LoggedInAsync(user);

        var empty = await app.SeedCaseAsync(user);
        var res = await client.SubmitAsync(empty.Id);
        Assert.Contains("Přiložte alespoň jeden soubor (videozáznam nebo archiv ZIP).", await res.Content.ReadAsStringAsync());

        // Nahrávání stále probíhá.
        var uploading = await app.SeedCaseAsync(user, CaseStatus.Draft, AttachmentStatus.Uploading);
        Assert.Contains("se ještě nahrává", await (await client.SubmitAsync(uploading.Id)).Content.ReadAsStringAsync());

        // Záznam o souboru existuje, ale soubor v úložišti chybí.
        var missing = await app.SeedCaseAsync(user, CaseStatus.Draft, AttachmentStatus.Complete);
        Assert.Contains("chybí v úložišti", await (await client.SubmitAsync(missing.Id)).Content.ReadAsStringAsync());

        foreach (var id in new[] { empty.Id, uploading.Id, missing.Id })
            Assert.Equal(CaseStatus.Draft, (await app.GetCaseAsync(id))!.Status);
        Assert.Equal(0, await app.Db(db => db.Handovers.CountAsync(x => x.CaseId == empty.Id || x.CaseId == uploading.Id || x.CaseId == missing.Id)));
    }

    [Fact]
    public async Task Opakovane_odeslani_nevytvori_druhe_predani()
    {
        var (user, client, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);

        // Druhý POST (např. dvojklik / F5) – stránka už případ vidí jako zamčený.
        var token = await client.GetTokenAsync("/Pcr/Cases/New");
        var again = await client.PostAsync($"/Pcr/Cases/{c.Id}/Review",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["Confirm"] = "true", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);

        // Přímé volání služby.
        var r = await app.WithScopeAsync(sp => sp.GetRequiredService<SubmissionService>().SubmitAsync(UploadClient.Principal(user), c.Id));
        Assert.Equal(SubmitStatus.AlreadySubmitted, r.Status);

        Assert.Equal(1, await app.Db(db => db.Handovers.CountAsync(x => x.CaseId == c.Id)));
        Assert.Equal(2, await app.Db(db => db.OutboxEmails.CountAsync(x => x.CaseId == c.Id)));   // 1 na adresáta
    }

    [Fact]
    public async Task Soubezne_odeslani_vytvori_prave_jedno_predani()
    {
        var (user, _, c) = await app.ReadyDraftAsync();
        var principal = UploadClient.Principal(user);
        var protocolsBefore = Directory.GetFiles(Path.Combine(app.StorageRoot, "protocols")).Length;

        // Každé volání má vlastní scope = vlastní DbContext a připojení.
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
            app.WithScopeAsync(sp => sp.GetRequiredService<SubmissionService>().SubmitAsync(principal, c.Id)))));

        Assert.Equal(1, results.Count(r => r.Status == SubmitStatus.Submitted));
        Assert.Equal(5, results.Count(r => r.Status == SubmitStatus.AlreadySubmitted));
        Assert.Equal(1, await app.Db(db => db.Handovers.CountAsync(x => x.CaseId == c.Id)));
        Assert.Equal(2, await app.Db(db => db.OutboxEmails.CountAsync(x => x.CaseId == c.Id)));   // 1 na adresáta
        Assert.Equal(protocolsBefore + 1, Directory.GetFiles(Path.Combine(app.StorageRoot, "protocols")).Length);
        Assert.Single(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.CaseSubmitted);
    }

    [Fact]
    public async Task Zaznam_o_predani_nelze_smazat_ani_zmenit_jeho_identitu()
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        await client.SubmitAsync(c.Id);

        await using var conn = new NpgsqlConnection(app.Db.ConnectionString);
        await conn.OpenAsync();
        foreach (var sql in new[]
                 {
                     $"update handovers set number = 'PRE-0000-000000' where case_id = '{c.Id}'",
                     $"update handovers set protocol_sha256 = 'x' where case_id = '{c.Id}'",
                     $"delete from handovers where case_id = '{c.Id}'",
                     "truncate handovers cascade",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        }
        // Snímek zůstává měnitelný kvůli budoucímu výmazu osobních údajů.
        await using var ok = new NpgsqlCommand($"update handovers set snapshot_json = snapshot_json where case_id = '{c.Id}'", conn);
        Assert.Equal(1, await ok.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Protokol_neni_dostupny_cizimu_uzivateli_ani_jine_roli()
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        await client.SubmitAsync(c.Id);

        var other = await app.LoggedInAsync(await app.CreateUserAsync("proto.other", Roles.Pcr));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/Pcr/Cases/{c.Id}?handler=Protocol")).StatusCode);

        var admin = await app.LoggedInAsync(await app.CreateUserAsync("proto.admin", Roles.Admin));
        var res = await admin.GetAsync($"/Pcr/Cases/{c.Id}?handler=Protocol");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("/Account/AccessDenied", res.Headers.Location!.PathAndQuery);

        // Protokol není dostupný přes statickou adresu.
        var h = await app.Db(db => db.Handovers.AsNoTracking().FirstAsync(x => x.CaseId == c.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/" + h.ProtocolStorageKey)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/data/" + h.ProtocolStorageKey)).StatusCode);
    }

    [Fact]
    public async Task Zmeneny_protokol_se_nevyda()
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        await client.SubmitAsync(c.Id);
        var h = await app.Db(db => db.Handovers.AsNoTracking().FirstAsync(x => x.CaseId == c.Id));
        var path = Path.Combine(app.StorageRoot, h.ProtocolStorageKey);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.AppendAllTextAsync(path, "podvrh");

        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync($"/Pcr/Cases/{c.Id}?handler=Protocol")).StatusCode);
    }
}

public class SubmissionSmtpDownTests(SmtpDownAppFactory app) : IClassFixture<SmtpDownAppFactory>
{
    [Fact]
    public async Task Vypadek_SMTP_neblokuje_predani_a_avizo_ceka_na_opakovani()
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        var res = await client.SubmitAsync(c.Id);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(CaseStatus.Submitted, (await app.GetCaseAsync(c.Id))!.Status);

        await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id));
        Assert.Equal(OutboxStatus.Pending, mail.Status);
        Assert.True(mail.Attempts >= 1);
        Assert.False(string.IsNullOrEmpty(mail.LastError));
        Assert.True(mail.NextAttemptAt > DateTimeOffset.UtcNow);
    }
}

public class SubmissionNoRecipientsTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Bez_prijemcu_se_predani_dokonci_a_avizo_je_oznacene_jako_selhane()
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id));
        Assert.Equal(OutboxStatus.Failed, mail.Status);
        Assert.Contains("nemá žádného aktivního uživatele s e-mailem", mail.LastError);

        // Smtp:Mode=None – fronta se nezpracovává.
        Assert.Equal(0, await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync()));
    }
}

public class OutboxUnitTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 8)]
    [InlineData(7, 60)]
    [InlineData(20, 60)]
    public void Backoff_roste_a_je_omezeny(int attempts, int minutes) => Assert.Equal(TimeSpan.FromMinutes(minutes), OutboxService.Backoff(attempts));

    [Fact]
    public void Snimek_se_serializuje_a_zachova_cestinu()
    {
        var s = new HandoverSnapshot(1, "PRE-2026-000001", DateTimeOffset.UnixEpoch,
            new("Policie České republiky", "PČR"), new("Magistrát města Chomutova", "MMCH"),
            new(Guid.Empty, "pcr", "Uživatel PČR"),
            new(Guid.Empty, "ČJ-1", "Název", "Modelová osoba Ž", null, 2031, DateTimeOffset.UnixEpoch),
            [new(Guid.Empty, "kamera.mp4", 10, new string('a', 64), "video/mp4", DateTimeOffset.UnixEpoch)]);
        var json = s.ToJson();
        Assert.Contains("Modelová osoba Ž", json);
        Assert.Equal(JsonSerializer.Serialize(HandoverSnapshot.FromJson(json), HandoverSnapshot.Json), json);
    }
}
