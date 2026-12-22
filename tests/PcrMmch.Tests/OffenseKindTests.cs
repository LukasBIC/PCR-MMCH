using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Tests;

public static class OffenseKindHelpers
{
    /// <summary>
    /// Odeslaný případ přes UI PČR (skutečné soubory a protokol) daného druhu. Neurčeno = simulace případu
    /// odeslaného před zavedením druhu (druh se po odeslání vynuluje přímo v DB).
    /// </summary>
    public static async Task<(Case Case, Attachment Video, string Number)> SubmittedOfKindAsync(this AppFactory app, OffenseKind kind)
    {
        var (_, client, c) = await app.ReadyDraftAsync();
        var submitKind = kind == OffenseKind.Unspecified ? OffenseKind.Traffic : kind;
        await app.Db(db => db.Cases.Where(x => x.Id == c.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.OffenseKind, submitKind)));
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        if (kind == OffenseKind.Unspecified)
            await app.Db(db => db.Cases.Where(x => x.Id == c.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.OffenseKind, OffenseKind.Unspecified)));
        var saved = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.Attachments).Include(x => x.Handover).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        return (saved, saved.Attachments.Single(), saved.Handover!.Number);
    }

    public static async Task<(AppUser User, HttpClient Client)> MmchWithGroupsAsync(this AppFactory app, MmchGroups groups)
    {
        var u = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch, groups: groups);
        return (u, await app.LoggedInAsync(u));
    }

    public static bool ShouldSee(MmchGroups groups, OffenseKind kind) =>
        groups != MmchGroups.None && (kind == OffenseKind.Unspecified || groups.HasFlag(CaseAccessService.GroupOf(kind)));
}

public class OffenseKindAccessTests(AppFactory app) : IClassFixture<AppFactory>
{
    public static readonly TheoryData<MmchGroups> AllGroupCombinations =
        new(MmchGroups.None, MmchGroups.Traffic, MmchGroups.General, MmchGroups.Traffic | MmchGroups.General);

    /// <summary>
    /// Všechny kombinace skupin (žádná, dopravní, obecné, obě) × druhy (dopravní, obecný, neurčeno) × všechny endpointy MMCH:
    /// přehled, seznam, detail, záložka videí, přehrání i stažení videa, protokol, převzetí, interní evidence,
    /// rok skartace a změna druhu. Cizí druh = 404 a záznam access.denied v auditu, žádná změna dat.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllGroupCombinations))]
    public async Task Pristup_MMCH_podle_skupin_na_vsech_endpointech(MmchGroups groups)
    {
        var cases = new Dictionary<OffenseKind, (Case Case, Attachment Video, string Number)>();
        foreach (var k in new[] { OffenseKind.Traffic, OffenseKind.General, OffenseKind.Unspecified })
            cases[k] = await app.SubmittedOfKindAsync(k);
        var (user, mmch) = await app.MmchWithGroupsAsync(groups);

        var home = await mmch.GetStringAsync("/");
        var list = await mmch.GetStringAsync("/Mmch/Cases");
        Assert.Equal(groups == MmchGroups.None, home.Contains("id=\"bez-skupiny\""));

        foreach (var (kind, (c, video, number)) in cases)
        {
            var see = OffenseKindHelpers.ShouldSee(groups, kind);
            var label = $"{groups} / {kind}";
            Assert.True(see == list.Contains(c.CaseNumber), $"seznam: {label}");
            Assert.True(see == home.Contains(c.CaseNumber), $"přehled: {label}");
            Assert.True(see == (await mmch.GetStringAsync($"/Mmch/Cases?q={number}")).Contains(c.CaseNumber), $"hledání: {label}");

            var detail = $"/Mmch/Cases/{c.Id}";
            var gets = new[]
            {
                detail, $"{detail}?tab=videa", $"{detail}?tab=historie", $"{detail}?handler=Protocol",
                $"{detail}/Videos/{video.Id}", $"{detail}/Videos/{video.Id}?download=1",
            };
            foreach (var url in gets)
            {
                var res = await mmch.GetAsync(url);
                Assert.True(see ? res.StatusCode == HttpStatusCode.OK : res.StatusCode == HttpStatusCode.NotFound, $"GET {url}: {label} → {res.StatusCode}");
            }

            if (!see)
            {
                var denied = await app.AuditForCaseAsync(c.Id);
                Assert.Contains(denied, a => a.Action == AuditService.Actions.AccessDenied && a.UserName == user.UserName && !a.Success);

                // Úkony nad cizím druhem: 404, nic se nezmění.
                var posts = new (string Handler, Dictionary<string, string> Form)[]
                {
                    ("Receive", new()),
                    ("Info", new() { ["EspisNumber"] = "CIZI", ["InfoVersion"] = "0" }),
                    ("ShredDate", new() { ["NewShredDate"] = DateTime.UtcNow.AddYears(20).ToString("yyyy-MM-dd"), ["InfoVersion"] = "0" }),
                    ("OffenseKind", new() { ["NewOffenseKind"] = "General", ["OffenseKindReason"] = "x", ["InfoVersion"] = "0" }),
                };
                foreach (var (handler, form) in posts)
                {
                    var res = await mmch.PostFormAsync($"{detail}?handler={handler}", form, tokenFrom: "/");
                    Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"POST {handler}: {label} → {res.StatusCode}");
                }
                var after = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.MmchInfo).AsNoTracking().FirstAsync(x => x.Id == c.Id));
                Assert.Equal(CaseStatus.Submitted, after.Status);
                Assert.Null(after.MmchInfo);
                Assert.Equal(kind, after.OffenseKind);
            }
        }

        // Počty podle druhu na přehledu odpovídají viditelným případům.
        if (groups != MmchGroups.None)
            Assert.Contains("id=\"pocty-druhu\"", home);
    }

    [Fact]
    public async Task Filtr_a_sloupec_druhu_v_seznamu()
    {
        var t = await app.SubmittedOfKindAsync(OffenseKind.Traffic);
        var g = await app.SubmittedOfKindAsync(OffenseKind.General);
        var u = await app.SubmittedOfKindAsync(OffenseKind.Unspecified);
        var (_, mmch) = await app.MmchWithGroupsAsync(MmchGroups.Traffic | MmchGroups.General);

        var traffic = await mmch.GetStringAsync("/Mmch/Cases?druh=dopravni");
        Assert.Contains(t.Case.CaseNumber, traffic);
        Assert.DoesNotContain(g.Case.CaseNumber, traffic);
        Assert.DoesNotContain(u.Case.CaseNumber, traffic);
        var unspecified = await mmch.GetStringAsync("/Mmch/Cases?druh=neurceno");
        Assert.Contains(u.Case.CaseNumber, unspecified);
        Assert.DoesNotContain(t.Case.CaseNumber, unspecified);
        var general = await mmch.GetStringAsync("/Mmch/Cases?druh=obecny");
        Assert.Contains(g.Case.CaseNumber, general);
        Assert.Contains("Obecný a ostatní", general);
        Assert.Contains("<th>Druh</th>", general);
        Assert.Contains("Dopravní", await mmch.GetStringAsync($"/Mmch/Cases/{t.Case.Id}"));
    }

    [Fact]
    public async Task Neurceny_pripad_zaradi_kdokoli_z_MMCH_a_pak_ho_vidi_jen_prislusna_skupina()
    {
        var (c, _, _) = await app.SubmittedOfKindAsync(OffenseKind.Unspecified);
        var (trafficUser, traffic) = await app.MmchWithGroupsAsync(MmchGroups.Traffic);
        var (_, general) = await app.MmchWithGroupsAsync(MmchGroups.General);
        var detail = $"/Mmch/Cases/{c.Id}";
        Assert.Contains("Zařadit jako", await traffic.GetStringAsync(detail));
        Assert.Equal(HttpStatusCode.OK, (await general.GetAsync(detail)).StatusCode);

        // Člen dopravní skupiny zařadí případ jako obecný (důvod u zařazení není povinný) → sám ho přestane vidět.
        var res = await traffic.PostFormAsync($"{detail}?handler=OffenseKind", new() { ["NewOffenseKind"] = "General", ["InfoVersion"] = "0" }, tokenFrom: detail);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/Mmch/Cases", res.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await traffic.GetAsync(detail)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await general.GetAsync(detail)).StatusCode);

        var saved = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.MmchInfo).Include(x => x.OffenseKindChanges).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        Assert.Equal(OffenseKind.Unspecified, saved.OffenseKind);             // údaj PČR zůstává
        Assert.Equal(OffenseKind.General, saved.EffectiveOffenseKind);
        var ch = Assert.Single(saved.OffenseKindChanges);
        Assert.Equal((OffenseKind.Unspecified, OffenseKind.General, trafficUser.Id), (ch.OldKind, ch.NewKind, ch.ChangedById));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.OffenseKindChanged && a.Detail!.Contains("Neurčeno → Obecný a ostatní"));
        Assert.Contains("Druh přestupku: Neurčeno → Obecný a ostatní", await general.GetStringAsync($"{detail}?tab=historie"));
    }

    [Fact]
    public async Task Opravu_smi_jen_clen_aktualni_skupiny_s_duvodem_a_pripad_prejde_do_druhe_skupiny()
    {
        var (c, _, number) = await app.SubmittedOfKindAsync(OffenseKind.Traffic);
        var (_, both) = await app.MmchWithGroupsAsync(MmchGroups.Traffic | MmchGroups.General);
        var (_, trafficOnly) = await app.MmchWithGroupsAsync(MmchGroups.Traffic);
        var (generalUser, generalOnly) = await app.MmchWithGroupsAsync(MmchGroups.General);
        var detail = $"/Mmch/Cases/{c.Id}";

        // Člen obecné skupiny dopravní případ nevidí ani neopraví (služba i stránka).
        var (r0, _) = await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>()
            .ChangeOffenseKindAsync(UploadClient.Principal(generalUser, Roles.Mmch), c.Id, OffenseKind.General, "pokus", 0));
        Assert.Equal(MmchResult.NotFound, r0);

        // Bez důvodu oprava neprojde.
        var noReason = await both.PostFormAsync($"{detail}?handler=OffenseKind", new() { ["NewOffenseKind"] = "General", ["InfoVersion"] = "0" }, tokenFrom: detail);
        Assert.Equal(HttpStatusCode.OK, noReason.StatusCode);
        Assert.Contains("Uveďte důvod opravy druhu přestupku.", await noReason.Content.ReadAsStringAsync());
        // Návrat na „Neurčeno“ není povolen.
        var (r1, _) = await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>()
            .ChangeOffenseKindAsync(UploadClient.Principal(generalUser, Roles.Mmch), c.Id, OffenseKind.Unspecified, "x", 0));
        Assert.Equal(MmchResult.Invalid, r1);

        var res = await trafficOnly.PostFormAsync($"{detail}?handler=OffenseKind",
            new() { ["NewOffenseKind"] = "General", ["OffenseKindReason"] = "Jde o rušení nočního klidu", ["InfoVersion"] = "0" }, tokenFrom: detail);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await trafficOnly.GetAsync(detail)).StatusCode);   // přešel do obecné skupiny
        Assert.Equal(HttpStatusCode.OK, (await generalOnly.GetAsync(detail)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await both.GetAsync(detail)).StatusCode);

        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        Assert.Equal(OffenseKind.Traffic, HandoverSnapshot.FromJson(h.SnapshotJson).Case.OffenseKind); // snímek PČR beze změny
        Assert.Contains(await app.AuditForCaseAsync(c.Id),
            a => a.Action == AuditService.Actions.OffenseKindChanged && a.Target == number && a.Detail == "druh Dopravní → Obecný a ostatní; důvod: Jde o rušení nočního klidu");
        // Historie: jeden záznam (aplikační role ji nesmí měnit ani mazat – DatabaseRoleTests).
        Assert.Equal(1, await app.Db(db => db.OffenseKindChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task PCR_druh_povinny_bez_vychozi_hodnoty_ulozi_se_do_snimku_a_protokolu_a_po_odeslani_nejde_zmenit()
    {
        var pcr = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var client = await app.LoggedInAsync(pcr);
        var form = await client.GetStringAsync("/Pcr/Cases/New");
        Assert.Contains("name=\"Input.OffenseKind\"", form);
        Assert.DoesNotContain("checked", System.Text.RegularExpressions.Regex.Match(form, "<fieldset class=\"field full kind-choice\">.*?</fieldset>",
            System.Text.RegularExpressions.RegexOptions.Singleline).Value);

        var fields = new Dictionary<string, string>
        {
            ["Input.CaseNumber"] = "KRPU-DRUH/TČ-2026",
            ["Input.Title"] = "Syntetický", ["Input.Offenders[0].Surname"] = "Modelová",
        };
        var missing = await client.PostFormAsync("/Pcr/Cases/New", new(fields));
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        Assert.Contains("Zvolte druh přestupku.", await missing.Content.ReadAsStringAsync());
        var bogus = await client.PostFormAsync("/Pcr/Cases/New", new(fields) { ["Input.OffenseKind"] = "Unspecified" });
        Assert.Contains("Zvolte druh přestupku.", await bogus.Content.ReadAsStringAsync());

        var ok = await client.PostFormAsync("/Pcr/Cases/New", new(fields) { ["Input.OffenseKind"] = "General" });
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        var c = await app.Db(db => db.Cases.Include(x => x.Offenders).AsNoTracking().SingleAsync(x => x.CaseNumber == "KRPU-DRUH/TČ-2026"));
        Assert.Equal(OffenseKind.General, c.OffenseKind);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4(150_000))).StatusCode);
        Assert.Contains("Obecný a ostatní", await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Review"));
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);

        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        var snap = HandoverSnapshot.FromJson(h.SnapshotJson);
        Assert.Equal(HandoverSnapshot.CurrentSchema, snap.Schema);
        Assert.Equal(OffenseKind.General, snap.Case.OffenseKind);
        Assert.Contains("\"offenseKind\": \"General\"", h.SnapshotJson);   // jako text (jsonb formátuje s mezerou)
        using (var doc = UglyToad.PdfPig.PdfDocument.Open(await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey))))
            Assert.Contains(Pdf.Flat("Druh přestupkuObecný a ostatní"), Pdf.Flat(string.Concat(doc.GetPages().Select(p => p.Text))));
        Assert.Contains("Obecný a ostatní", await client.GetStringAsync($"/Pcr/Cases/{c.Id}"));

        // Po odeslání PČR druh nezmění (úprava zamčeného případu se nepovolí).
        await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit", new(fields) { ["Input.OffenseKind"] = "Traffic", ["Input.Version"] = "0" }, tokenFrom: "/");
        Assert.Equal(OffenseKind.General, (await app.GetCaseAsync(c.Id))!.OffenseKind);

        // Rozpracovaný případ bez druhu (z doby před zavedením) nejde odeslat.
        var (_, c2Client, c2) = await app.ReadyDraftAsync();
        await app.Db(db => db.Cases.Where(x => x.Id == c2.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.OffenseKind, OffenseKind.Unspecified)));
        await c2Client.SubmitAsync(c2.Id);
        Assert.Equal(CaseStatus.Draft, (await app.GetCaseAsync(c2.Id))!.Status);
        Assert.Contains("Zvolte druh přestupku", await c2Client.GetStringAsync($"/Pcr/Cases/{c2.Id}/Review"));
    }

    [Fact]
    public async Task Admin_prirazuje_skupiny_s_auditem_avizem_a_odhlasenim_a_nevidi_obsah()
    {
        var (_, admin) = await app.AdminAsync();
        var (u, mmch) = await app.MmchWithGroupsAsync(MmchGroups.None);
        var (c, _, _) = await app.SubmittedOfKindAsync(OffenseKind.Traffic);
        Assert.Contains("id=\"bez-skupiny\"", await mmch.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync($"/Mmch/Cases/{c.Id}")).StatusCode);
        var stamp = await app.Db(db => db.Users.Where(x => x.Id == u.Id).Select(x => x.SecurityStamp).FirstAsync());

        var edit = $"/Admin/Users/{u.Id}";
        Assert.Contains("Dopravní přestupky", await admin.GetStringAsync(edit));
        await admin.PostFormAsync(edit, new()
        {
            ["Input.FullName"] = u.FullName, ["Input.Role"] = Roles.Mmch, ["IsActive"] = "true", ["Input.GroupTraffic"] = "true",
        });
        var saved = await app.Db(db => db.Users.AsNoTracking().FirstAsync(x => x.Id == u.Id));
        Assert.Equal(MmchGroups.Traffic, saved.MmchGroups);
        Assert.NotEqual(stamp, saved.SecurityStamp);                         // odhlášení do 1 minuty
        var ev = await app.Db(db => db.AuditEvents.AsNoTracking().Where(a => a.Action == AuditService.Actions.UserGroupsChanged && a.Target == u.UserName).ToListAsync());
        Assert.Equal("bez skupiny → Dopravní přestupky", Assert.Single(ev).Detail);
        var notice = await app.Db(db => db.OutboxEmails.AsNoTracking().Where(m => m.Kind == OutboxKind.Security && m.Body.Contains(u.UserName!)).ToListAsync());
        Assert.Contains(notice, m => m.Body.Contains("změna skupin MMCH") && m.Body.Contains("Dopravní přestupky"));

        // Přístup platí hned (skupiny se čtou z DB) – nová relace případ vidí.
        var fresh = await app.LoggedInAsync(u);
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync($"/Mmch/Cases/{c.Id}")).StatusCode);
        Assert.Contains("Dopravní přestupky", await admin.GetStringAsync("/Admin/Users"));

        // Admin: skartační přehled bez druhu u jednotlivých případů, k obsahu případů přístup nemá.
        var retention = await admin.GetStringAsync("/Admin/Retention");
        Assert.Contains("id=\"skartace-pocty\"", retention);
        Assert.DoesNotContain("Dopravní</", retention);   // druh jen jako počty, ne u jednotlivých případů
        Assert.NotEqual(HttpStatusCode.OK, (await admin.GetAsync($"/Mmch/Cases/{c.Id}")).StatusCode);
    }

    [Fact]
    public async Task Export_auditu_obsahuje_druh_pripadu()
    {
        var (c, _, _) = await app.SubmittedOfKindAsync(OffenseKind.General);
        var (_, admin) = await app.AdminAsync();
        var csv = await admin.GetStringAsync($"/Admin/Audit?handler=Csv&objekt={c.Id}");
        Assert.Contains("\"Druh přestupku\"", csv);
        Assert.Contains($"\"{c.Id}\";\"Obecný a ostatní\"", csv);
    }
}

public class OffenseKindNoticeTests(KindRecipientsAppFactory app) : IClassFixture<KindRecipientsAppFactory>
{
    [Theory]
    [InlineData(OffenseKind.Traffic, "doprava@example.invalid", "obecne@example.invalid")]
    [InlineData(OffenseKind.General, "obecne@example.invalid", "doprava@example.invalid")]
    public async Task Avizo_jde_prijemcum_podle_druhu(OffenseKind kind, string expected, string notExpected)
    {
        var (c, _, _) = await app.SubmittedOfKindAsync(kind);
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id));
        Assert.Contains(expected, mail.To);
        Assert.DoesNotContain(notExpected, mail.To);
        Assert.DoesNotContain("spolecni@example.invalid", mail.To);
        Assert.Contains($"Druh přestupku: {PcrMmch.Web.Infrastructure.CaseDisplay.KindLabel(kind)}", mail.Body);
    }

    [Fact]
    public Task Neurceno_dostanou_obe_skupiny() => app.WithScopeAsync(sp =>
    {
        var o = sp.GetRequiredService<OutboxService>();
        Assert.Equal(["doprava@example.invalid", "obecne@example.invalid"], o.RecipientsFor(OffenseKind.Unspecified).Order());
        return Task.FromResult(0);
    });
}

public class OffenseKindCommonRecipientsTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    [Fact]
    public Task Bez_nastaveni_podle_druhu_jdou_avize_spolecnym_prijemcum() => app.WithScopeAsync(sp =>
    {
        var o = sp.GetRequiredService<OutboxService>();
        Assert.NotEmpty(o.Recipients());
        foreach (var k in new[] { OffenseKind.Traffic, OffenseKind.General, OffenseKind.Unspecified })
            Assert.Equal(o.Recipients(), o.RecipientsFor(k));
        return Task.FromResult(0);
    });
}

/// <summary>Příjemci avíz podle druhu přestupku.</summary>
public class KindRecipientsAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Notifications:Recipients:0"] = "spolecni@example.invalid",
        ["Notifications:TrafficRecipients:0"] = "doprava@example.invalid",
        ["Notifications:GeneralRecipients:0"] = "obecne@example.invalid",
    };
}
