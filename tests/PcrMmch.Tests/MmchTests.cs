using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

public class MmchTests(AppFactory app) : IClassFixture<AppFactory>
{
    private record Submitted(AppUser Pcr, HttpClient PcrClient, Case Case, Attachment Mp4, byte[] Mp4Bytes, Attachment Avi, string Number);

    /// <summary>Případ odeslaný přes UI PČR: MP4 + AVI se známým obsahem.</summary>
    private async Task<Submitted> SubmittedCaseAsync()
    {
        var pcr = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var c = await app.SeedCaseAsync(pcr);
        var client = await app.LoggedInAsync(pcr);
        var mp4 = FakeVideo.Mp4(300_000);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "ulice_kamera.mp4", mp4)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "starsi_zaznam.avi", FakeVideo.Avi(100_000))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var saved = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.Attachments).Include(x => x.Handover).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        return new(pcr, client, saved, saved.Attachments.Single(a => a.OriginalFileName.EndsWith(".mp4")), mp4,
            saved.Attachments.Single(a => a.OriginalFileName.EndsWith(".avi")), saved.Handover!.Number);
    }

    private async Task<(AppUser User, HttpClient Client)> MmchAsync()
    {
        var u = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        return (u, await app.LoggedInAsync(u));
    }

    private static string Video(Guid caseId, Guid attId, bool download = false) =>
        $"/Mmch/Cases/{caseId}/Videos/{attId}" + (download ? "?download=1" : "");

    [Fact]
    public async Task Prehled_a_seznam_obsahuji_odeslane_pripady_ale_ne_rozpracovane()
    {
        var s = await SubmittedCaseAsync();
        var draft = await app.SeedCaseAsync(s.Pcr);
        var (_, mmch) = await MmchAsync();

        var home = await mmch.GetStringAsync("/");
        Assert.Contains("<h1>Přehled MMCH</h1>", home);
        Assert.Contains("Přijaté případy", home); // položka menu
        Assert.Contains(s.Case.CaseNumber, home);
        Assert.DoesNotContain(draft.CaseNumber, home);

        var list = await mmch.GetStringAsync("/Mmch/Cases");
        Assert.Contains(s.Case.CaseNumber, list);
        Assert.DoesNotContain(draft.CaseNumber, list);

        // Hledání podle čísla předání; filtr převzatých případ nezobrazí.
        Assert.Contains(s.Case.CaseNumber, await mmch.GetStringAsync($"/Mmch/Cases?q={s.Number}"));
        Assert.DoesNotContain(s.Case.CaseNumber, await mmch.GetStringAsync($"/Mmch/Cases?q={s.Number}&stav=prevzate"));
    }

    [Fact]
    public async Task Detail_zobrazi_udaje_a_zapise_audit_rozpracovany_pripad_je_404()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();

        var html = await mmch.GetStringAsync($"/Mmch/Cases/{s.Case.Id}");
        Assert.Contains(s.Case.OffenderName, html);
        Assert.Contains(s.Number, html);
        Assert.Contains("Potvrdit převzetí", html);
        Assert.Contains(await app.AuditForCaseAsync(s.Case.Id), a => a.Action == AuditService.Actions.CaseViewed && a.UserName.StartsWith("mmch."));

        var videos = await mmch.GetStringAsync($"/Mmch/Cases/{s.Case.Id}?tab=videa");
        Assert.Contains("ulice_kamera.mp4", videos);
        Assert.Contains(s.Mp4.Sha256!, videos);
        Assert.Contains($"prehrat={s.Mp4.Id}", videos);
        Assert.DoesNotContain($"prehrat={s.Avi.Id}", videos); // AVI jen ke stažení

        var player = await mmch.GetStringAsync($"/Mmch/Cases/{s.Case.Id}?tab=videa&prehrat={s.Mp4.Id}");
        Assert.Contains($"<video controls preload=\"none\" src=\"{Video(s.Case.Id, s.Mp4.Id)}\"", player);

        var draft = await app.SeedCaseAsync(s.Pcr, CaseStatus.Draft, AttachmentStatus.Complete);
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync($"/Mmch/Cases/{draft.Id}")).StatusCode);
        Assert.Contains(await app.AuditForCaseAsync(draft.Id), a => a.Action == AuditService.Actions.AccessDenied);
    }

    [Fact]
    public async Task Prehrani_podporuje_Range_a_audituje_jen_zacatek()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();
        var url = Video(s.Case.Id, s.Mp4.Id);

        var full = await mmch.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("video/mp4", full.Content.Headers.ContentType!.MediaType);
        Assert.Equal(s.Mp4Bytes, await full.Content.ReadAsByteArrayAsync());
        Assert.Contains("bytes", full.Headers.AcceptRanges);
        Assert.Null(full.Content.Headers.ContentDisposition);

        async Task<HttpResponseMessage> RangeAsync(long from, long to)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(from, to);
            return await mmch.SendAsync(req);
        }
        var first = await RangeAsync(0, 99);
        Assert.Equal(HttpStatusCode.PartialContent, first.StatusCode);
        Assert.Equal(s.Mp4Bytes[..100], await first.Content.ReadAsByteArrayAsync());
        var middle = await RangeAsync(1000, 1999);
        Assert.Equal(HttpStatusCode.PartialContent, middle.StatusCode);
        Assert.Equal(s.Mp4Bytes[1000..2000], await middle.Content.ReadAsByteArrayAsync());

        // Bez Range + od nuly = 2 záznamy; pokračování (1000-) se neaudituje.
        var played = (await app.AuditForCaseAsync(s.Case.Id)).Where(a => a.Action == AuditService.Actions.AttachmentPlayed).ToList();
        Assert.Equal(2, played.Count);
        Assert.All(played, a => Assert.Equal($"attachment:{s.Mp4.Id}", a.Target));
        Assert.All(played, a => Assert.DoesNotContain("ulice_kamera", a.Detail ?? ""));
    }

    [Fact]
    public async Task Stazeni_originalu_vraci_puvodni_nazev_a_audituje()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();

        var res = await mmch.GetAsync(Video(s.Case.Id, s.Mp4.Id, download: true));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("ulice_kamera.mp4", res.Content.Headers.ContentDisposition.FileNameStar ?? res.Content.Headers.ContentDisposition.FileName?.Trim('"'));
        Assert.Equal(s.Mp4Bytes, await res.Content.ReadAsByteArrayAsync());

        var avi = await mmch.GetAsync(Video(s.Case.Id, s.Avi.Id, download: true));
        Assert.Equal(HttpStatusCode.OK, avi.StatusCode);

        var downloads = (await app.AuditForCaseAsync(s.Case.Id)).Where(a => a.Action == AuditService.Actions.AttachmentDownloaded).ToList();
        Assert.Equal(2, downloads.Count);
        Assert.Contains(downloads, a => a.Detail!.Contains(s.Number));
    }

    [Fact]
    public async Task Videa_nejsou_dostupna_PCR_adminovi_cizimu_pripadu_rozpracovanemu_ani_skartovanemu()
    {
        var s = await SubmittedCaseAsync();
        var other = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();
        var url = Video(s.Case.Id, s.Mp4.Id, download: true);

        // PČR (i autor případu) a admin: role nestačí → přesměrování na odepřený přístup.
        foreach (var client in new[] { s.PcrClient, await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..16], Roles.Admin)) })
        {
            foreach (var u in new[] { url, $"/Mmch/Cases/{s.Case.Id}", $"/Mmch/Cases/{s.Case.Id}?handler=Protocol", "/Mmch/Cases" })
            {
                var r = await client.GetAsync(u);
                Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
                Assert.StartsWith("/Account/AccessDenied", r.Headers.Location!.PathAndQuery);
            }
        }
        // Nepřihlášený → login.
        var anon = await app.CreateBrowser().GetAsync(url);
        Assert.StartsWith("/Account/Login", anon.Headers.Location!.PathAndQuery);

        // Příloha jiného případu pod cizím ID případu.
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync(Video(s.Case.Id, other.Mp4.Id))).StatusCode);

        // Rozpracovaný případ s dokončenou přílohou.
        var draft = await app.SeedCaseAsync(s.Pcr, CaseStatus.Draft, AttachmentStatus.Complete);
        var draftAtt = await app.Db(db => db.Attachments.AsNoTracking().FirstAsync(a => a.CaseId == draft.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync(Video(draft.Id, draftAtt.Id))).StatusCode);

        // Skartovaný případ: videa ani protokol.
        await app.Db(db => db.Cases.Where(c => c.Id == other.Case.Id).ExecuteUpdateAsync(x => x.SetProperty(c => c.PurgedAt, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync(Video(other.Case.Id, other.Mp4.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync($"/Mmch/Cases/{other.Case.Id}?handler=Protocol")).StatusCode);
        Assert.Contains("Soubory případu byly skartovány", await mmch.GetStringAsync($"/Mmch/Cases/{other.Case.Id}?tab=videa"));

        // Soubory nejsou na statických adresách.
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync("/" + s.Mp4.StorageKey)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync("/data/" + s.Mp4.StorageKey)).StatusCode);
    }

    [Fact]
    public async Task Prevzeti_se_zaznamena_jednou_i_pri_opakovani_a_PCR_ho_vidi()
    {
        var s = await SubmittedCaseAsync();
        var (user, mmch) = await MmchAsync();
        var url = $"/Mmch/Cases/{s.Case.Id}?handler=Receive";

        var res = await mmch.PostFormAsync(url, new(), tokenFrom: $"/Mmch/Cases/{s.Case.Id}");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("Převzetí případu bylo potvrzeno", await mmch.GetStringAsync(res.Headers.Location!.OriginalString));

        var c = await app.GetCaseAsync(s.Case.Id);
        Assert.Equal(CaseStatus.Received, c!.Status);
        Assert.Equal(user.Id, c.ReceivedById);
        Assert.NotNull(c.ReceivedAt);

        // Opakovaný POST i souběžná volání služby převzetí nezopakují.
        await mmch.PostFormAsync(url, new(), tokenFrom: $"/Mmch/Cases/{s.Case.Id}");
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>().ReceiveAsync(UploadClient.Principal(user, Roles.Mmch), s.Case.Id)))));
        Assert.All(results, r => Assert.Equal(MmchResult.AlreadyDone, r));
        Assert.Single(await app.AuditForCaseAsync(s.Case.Id), a => a.Action == AuditService.Actions.CaseReceived);

        var pcrDetail = await s.PcrClient.GetStringAsync($"/Pcr/Cases/{s.Case.Id}");
        Assert.Contains("Převzato", pcrDetail);
    }

    [Fact]
    public async Task Soubezne_prevzeti_uspeje_prave_jednou()
    {
        var s = await SubmittedCaseAsync();
        var (user, _) = await MmchAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() =>
            app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>().ReceiveAsync(UploadClient.Principal(user, Roles.Mmch), s.Case.Id)))));
        Assert.Equal(1, results.Count(r => r == MmchResult.Ok));
        Assert.Single(await app.AuditForCaseAsync(s.Case.Id), a => a.Action == AuditService.Actions.CaseReceived);
    }

    [Fact]
    public async Task Interni_evidence_se_ulozi_s_auditem_bez_hodnot_a_PCR_ji_nevidi()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();
        var detail = $"/Mmch/Cases/{s.Case.Id}";
        const string espis = "MMCH-SYNT-2026/123";
        const string note = "Syntetická interní poznámka – Modelová Osoba Ž";

        var res = await mmch.PostFormAsync($"{detail}?handler=Info", new() { ["EspisNumber"] = espis, ["Note"] = note, ["InfoVersion"] = "0" }, tokenFrom: detail);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        var info = await app.Db(db => db.MmchCaseInfos.AsNoTracking().SingleAsync(i => i.CaseId == s.Case.Id));
        Assert.Equal(espis, info.EspisNumber);
        Assert.Equal(note, info.Note);
        var html = await mmch.GetStringAsync(detail);
        Assert.Contains(espis, html);
        Assert.Contains($"value=\"{info.UpdatedAt.UtcTicks}\"", html);

        // Hledání podle eSPIS.
        Assert.Contains(s.Case.CaseNumber, await mmch.GetStringAsync($"/Mmch/Cases?q=SYNT-2026/123"));

        var ev = Assert.Single(await app.AuditForCaseAsync(s.Case.Id), a => a.Action == AuditService.Actions.MmchInfoUpdated);
        Assert.DoesNotContain("Modelová", ev.Detail);
        Assert.DoesNotContain(espis, ev.Detail);
        Assert.Contains("eSPIS", ev.Detail);

        // Údaje PČR zůstaly beze změny, PČR interní evidenci nevidí.
        var c = await app.GetCaseAsync(s.Case.Id);
        Assert.Equal(s.Case.OffenderName, c!.OffenderName);
        var pcr = await s.PcrClient.GetStringAsync($"/Pcr/Cases/{s.Case.Id}");
        Assert.DoesNotContain(espis, pcr);
        Assert.DoesNotContain("Syntetická interní poznámka", pcr);
    }

    [Fact]
    public async Task Soubezna_zmena_interni_evidence_je_odmitnuta()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();
        var detail = $"/Mmch/Cases/{s.Case.Id}";
        await mmch.PostFormAsync($"{detail}?handler=Info", new() { ["EspisNumber"] = "PRVNI", ["InfoVersion"] = "0" }, tokenFrom: detail);

        // Druhý pracovník měl formulář načtený před první změnou (verze 0).
        var res = await mmch.PostFormAsync($"{detail}?handler=Info", new() { ["EspisNumber"] = "DRUHY", ["InfoVersion"] = "0" }, tokenFrom: detail);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("mezitím změnil jiný pracovník", await res.Content.ReadAsStringAsync());
        Assert.Equal("PRVNI", (await app.Db(db => db.MmchCaseInfos.AsNoTracking().SingleAsync(i => i.CaseId == s.Case.Id))).EspisNumber);

        // Příliš dlouhá hodnota.
        var info = await app.Db(db => db.MmchCaseInfos.AsNoTracking().SingleAsync(i => i.CaseId == s.Case.Id));
        var tooLong = await mmch.PostFormAsync($"{detail}?handler=Info",
            new() { ["EspisNumber"] = new string('x', 101), ["InfoVersion"] = info.UpdatedAt.UtcTicks.ToString() }, tokenFrom: detail);
        Assert.Contains("nejvýše 100 znaků", await tooLong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MMCH_stahne_protokol_a_odkaz_z_aviza_vede_na_detail()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();

        var res = await mmch.GetAsync($"/Mmch/Cases/{s.Case.Id}?handler=Protocol");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/pdf", res.Content.Headers.ContentType!.MediaType);
        Assert.Contains(await app.AuditForCaseAsync(s.Case.Id), a => a.Action == AuditService.Actions.ProtocolDownloaded && a.UserName.StartsWith("mmch."));

        // Avízo odkazuje na /Mmch/Cases/{id} (viz SubmissionTests) – stránka existuje a je pro MMCH dostupná.
        Assert.Equal(HttpStatusCode.OK, (await mmch.GetAsync($"/Mmch/Cases/{s.Case.Id}")).StatusCode);

        // Nepřihlášený pracovník z odkazu v e-mailu skončí na přihlášení s návratem na detail.
        var anon = await app.CreateBrowser().GetAsync($"/Mmch/Cases/{s.Case.Id}");
        Assert.Equal(HttpStatusCode.Redirect, anon.StatusCode);
        Assert.Contains(Uri.EscapeDataString($"/Mmch/Cases/{s.Case.Id}"), anon.Headers.Location!.Query);
    }

    [Fact]
    public async Task Prevzeti_bez_antiforgery_tokenu_je_odmitnuto()
    {
        var s = await SubmittedCaseAsync();
        var (_, mmch) = await MmchAsync();
        var res = await mmch.PostAsync($"/Mmch/Cases/{s.Case.Id}?handler=Receive", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(CaseStatus.Submitted, (await app.GetCaseAsync(s.Case.Id))!.Status);
    }
}
