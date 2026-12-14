using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Tests;

public static class AdminHelpers
{
    public static async Task<(AppUser User, HttpClient Client)> AdminAsync(this AppFactory app)
    {
        var u = await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..16], Roles.Admin);
        return (u, await app.LoggedInAsync(u));
    }

    /// <summary>Odeslaný případ se skutečnými soubory a protokolem; volitelně převzatý a s rokem skartace v minulosti.</summary>
    public static async Task<Case> SubmittedCaseAsync(this AppFactory app, bool received = true, int? shredYear = null)
    {
        var (_, client, c) = await app.ReadyDraftAsync(files: 2);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var year = shredYear ?? DateTime.UtcNow.Year - 1;
        await app.Db(db => db.Cases.Where(x => x.Id == c.Id).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.ShredYear, year)
            .SetProperty(p => p.Status, received ? CaseStatus.Received : CaseStatus.Submitted)));
        return (await app.GetCaseAsync(c.Id))!;
    }

    /// <summary>Dočasné heslo ze stránky (Razor kóduje znaky jako + do HTML entit, prohlížeč je zobrazí správně).</summary>
    public static string? Secret(string html) =>
        Regex.Match(html, "<div class=\"secret mono\">([^<]+)</div>") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
}

public class AdminAccessTests(AppFactory app) : IClassFixture<AppFactory>
{
    public static readonly string[] AdminPages = ["/Admin/Users", "/Admin/Users/New", "/Admin/Audit", "/Admin/Retention", "/Admin/Outbox"];

    [Fact]
    public async Task Administrace_je_jen_pro_admina()
    {
        var (_, admin) = await app.AdminAsync();
        foreach (var p in AdminPages)
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(p)).StatusCode);

        foreach (var role in new[] { Roles.Pcr, Roles.Mmch })
        {
            var client = await app.LoggedInAsync(await app.CreateUserAsync($"{role.ToLowerInvariant()}.{Guid.NewGuid():N}"[..16], role));
            foreach (var p in AdminPages)
            {
                var r = await client.GetAsync(p);
                Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
                Assert.StartsWith("/Account/AccessDenied", r.Headers.Location!.PathAndQuery);
            }
        }
    }

    [Fact]
    public async Task Admin_nevidi_obsah_pripadu_v_prehledu_ani_ve_skartaci()
    {
        var c = await app.SubmittedCaseAsync();
        var (_, admin) = await app.AdminAsync();
        foreach (var page in new[] { "/", "/Admin/Retention", "/Admin/Retention?stav=kandidati" })
        {
            var html = await admin.GetStringAsync(page);
            Assert.DoesNotContain(c.OffenderInfo, html);
            Assert.DoesNotContain(c.Title, html);
            Assert.DoesNotContain("kamera_1.mp4", html);
        }
        Assert.Contains(c.CaseNumber, await admin.GetStringAsync("/Admin/Retention"));
        // Ani přímé adresy případů a videí.
        foreach (var u in new[] { $"/Mmch/Cases/{c.Id}", $"/Pcr/Cases/{c.Id}" })
            Assert.Equal(HttpStatusCode.Redirect, (await admin.GetAsync(u)).StatusCode);
    }
}

public class AdminUserTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Zalozeni_uzivatele_zobrazi_docasne_heslo_jen_jednou_a_vynuti_zmenu()
    {
        var (_, admin) = await app.AdminAsync();
        var res = await admin.PostFormAsync("/Admin/Users/New", new()
        {
            ["UserName"] = "novy.referent", ["Input.FullName"] = "Syntetický referent", ["Input.Email"] = "referent@example.invalid", ["Input.Role"] = Roles.Mmch,
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        var password = AdminHelpers.Secret(html);
        Assert.NotNull(password);
        Assert.Equal(20, password!.Length);
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());

        // Heslo není v auditu.
        var ev = await app.WithScopeAsync(sp => sp.GetRequiredService<PcrMmch.Web.Data.AppDbContext>().AuditEvents.AsNoTracking()
            .SingleAsync(e => e.Action == AuditService.Actions.UserCreated && e.Target == "novy.referent"));
        Assert.DoesNotContain(password, ev.Detail ?? "");
        Assert.Contains("role=Mmch", ev.Detail);

        // Přihlášení dočasným heslem → povinná změna hesla.
        var browser = app.CreateBrowser();
        var login = await browser.LoginAsync("novy.referent", password);
        Assert.Equal("/Account/ChangePassword", login.Headers.Location!.OriginalString);

        // Duplicitní a neplatné jméno.
        var dup = await admin.PostFormAsync("/Admin/Users/New", new() { ["UserName"] = "novy.referent", ["Input.FullName"] = "X", ["Input.Role"] = Roles.Pcr });
        Assert.Contains("už existuje", await dup.Content.ReadAsStringAsync());
        var bad = await admin.PostFormAsync("/Admin/Users/New", new() { ["UserName"] = "jméno s mezerou", ["Input.FullName"] = "X", ["Input.Role"] = Roles.Pcr });
        Assert.Contains("bez diakritiky", await bad.Content.ReadAsStringAsync());
        var role = await admin.PostFormAsync("/Admin/Users/New", new() { ["UserName"] = "spatna.role", ["Input.FullName"] = "X", ["Input.Role"] = "Root" });
        Assert.Contains("Neplatná role", await role.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Zmena_role_a_deaktivace_odhlasi_a_zablokuji_prihlaseni()
    {
        var (_, admin) = await app.AdminAsync();
        var user = await app.CreateUserAsync("zmena.role", Roles.Pcr);
        var stamp = user.SecurityStamp;
        var url = $"/Admin/Users/{user.Id}";

        var res = await admin.PostFormAsync(url, new() { ["Input.FullName"] = "Nové jméno", ["Input.Role"] = Roles.Mmch, ["IsActive"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var after = await app.WithScopeAsync(async sp =>
        {
            var um = sp.GetRequiredService<UserManager<AppUser>>();
            var u = (await um.FindByIdAsync(user.Id.ToString()))!;
            return (u, await um.GetRolesAsync(u));
        });
        Assert.Equal("Nové jméno", after.u.FullName);
        Assert.Equal([Roles.Mmch], after.Item2);
        Assert.NotEqual(stamp, after.u.SecurityStamp);

        await admin.PostFormAsync(url, new() { ["Input.FullName"] = "Nové jméno", ["Input.Role"] = Roles.Mmch, ["IsActive"] = "false" });
        var login = await app.CreateBrowser().LoginAsync("zmena.role");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode); // zůstává na přihlášení s chybou
        Assert.Contains(await app.AuditForUserAsync("zmena.role"), e => e.Action == AuditService.Actions.UserUpdated && e.Detail!.Contains("deaktivován"));
    }

    [Fact]
    public async Task Admin_se_nemuze_vyradit_sam_a_posledni_admin_zustane()
    {
        var (me, admin) = await app.AdminAsync();
        var self = await admin.PostFormAsync($"/Admin/Users/{me.Id}", new() { ["Input.FullName"] = "Já", ["Input.Role"] = Roles.Pcr, ["IsActive"] = "true" });
        Assert.Contains("Vlastní účet nelze", await self.Content.ReadAsStringAsync());
        var off = await admin.PostFormAsync($"/Admin/Users/{me.Id}", new() { ["Input.FullName"] = "Já", ["Input.Role"] = Roles.Admin });
        Assert.Contains("Vlastní účet nelze", await off.Content.ReadAsStringAsync());

        // Služba: deaktivace posledního aktivního admina jiným (simulovaným) uživatelem je odmítnuta.
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<PcrMmch.Web.Data.AppDbContext>();
            await db.Users.Where(u => u.Id != me.Id && db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.Admin)))
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, false));
            var svc = sp.GetRequiredService<UserAdminService>();
            var r = await svc.UpdateAsync(UploadClient.Principal(new AppUser { Id = Guid.NewGuid() }, Roles.Admin), me.Id, "Já", null, Roles.Admin, false);
            Assert.False(r.Ok);
            Assert.Contains("aspoň jeden aktivní administrátor", r.Error);
            return 0;
        });
    }

    [Fact]
    public async Task Reset_hesla_a_odblokovani()
    {
        var (_, admin) = await app.AdminAsync();
        var user = await app.CreateUserAsync("reset.hesla", Roles.Pcr);
        await app.WithScopeAsync(async sp =>
        {
            var um = sp.GetRequiredService<UserManager<AppUser>>();
            await um.SetLockoutEndDateAsync((await um.FindByIdAsync(user.Id.ToString()))!, DateTimeOffset.UtcNow.AddHours(1));
            return 0;
        });
        var page = await admin.GetStringAsync($"/Admin/Users/{user.Id}");
        Assert.Contains("Zablokován", page);

        var unlock = await admin.PostFormAsync($"/Admin/Users/{user.Id}?handler=Unlock", new(), tokenFrom: $"/Admin/Users/{user.Id}");
        Assert.Equal(HttpStatusCode.Redirect, unlock.StatusCode);
        Assert.DoesNotContain("Zablokován do", await admin.GetStringAsync($"/Admin/Users/{user.Id}"));

        var reset = await admin.PostFormAsync($"/Admin/Users/{user.Id}?handler=ResetPassword", new(), tokenFrom: $"/Admin/Users/{user.Id}");
        var password = AdminHelpers.Secret(await reset.Content.ReadAsStringAsync());
        Assert.NotNull(password);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateBrowser().LoginAsync("reset.hesla")).StatusCode); // staré heslo neplatí
        Assert.Equal("/Account/ChangePassword", (await app.CreateBrowser().LoginAsync("reset.hesla", password!)).Headers.Location!.OriginalString);

        var events = await app.AuditForUserAsync("reset.hesla");
        Assert.Contains(events, e => e.Action == AuditService.Actions.PasswordReset);
        Assert.Contains(events, e => e.Action == AuditService.Actions.UserUnlocked);
        Assert.All(events, e => Assert.DoesNotContain(password!, e.Detail ?? ""));
    }

    [Fact]
    public async Task Auditni_log_filtruje_a_strankuje()
    {
        var (me, admin) = await app.AdminAsync();
        var html = await admin.GetStringAsync($"/Admin/Audit?akce=login.success&uzivatel={me.UserName}");
        Assert.Contains("Přihlášení", html);
        Assert.Contains(me.UserName!, html);
        Assert.Contains("1 událostí", html);

        await app.CreateBrowser().LoginAsync(me.UserName!, "spatne-heslo-123");
        var failed = await admin.GetStringAsync($"/Admin/Audit?neuspechy=true&uzivatel={me.UserName}");
        Assert.Contains("Neúspěšné přihlášení", failed);
        Assert.DoesNotContain("spatne-heslo", failed);

        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        Assert.Contains("Přihlášení", await admin.GetStringAsync($"/Admin/Audit?od={today}&do={today}&uzivatel={me.UserName}"));
        Assert.Contains("Žádné události", await admin.GetStringAsync($"/Admin/Audit?od=2000-01-01&do=2000-01-02"));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Admin/Audit?strana=99999")).StatusCode);
    }
}

public class AdminRetentionTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Kandidati_podle_vychoziho_pravidla_a_pozastaveni()
    {
        var old = await app.SubmittedCaseAsync();                                         // převzatý, rok skartace loni
        var notReceived = await app.SubmittedCaseAsync(received: false);                    // nepřevzatý
        var thisYear = await app.SubmittedCaseAsync(shredYear: DateTime.UtcNow.Year);      // letos – AfterShredYear ještě ne
        var ids = await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().Candidates().Select(c => c.Id).ToListAsync());
        Assert.Contains(old.Id, ids);
        Assert.DoesNotContain(notReceived.Id, ids);
        Assert.DoesNotContain(thisYear.Id, ids);

        var (_, admin) = await app.AdminAsync();
        Assert.Contains("Kandidát výmazu", await admin.GetStringAsync("/Admin/Retention?stav=kandidati"));

        // Pozastavení vyžaduje důvod.
        var noReason = await admin.PostFormAsync($"/Admin/Retention?handler=Hold&id={old.Id}", new() { ["Reason"] = " " }, tokenFrom: "/Admin/Retention");
        Assert.Equal(HttpStatusCode.Redirect, noReason.StatusCode);
        Assert.False((await app.GetCaseAsync(old.Id))!.RetentionHold);

        await admin.PostFormAsync($"/Admin/Retention?handler=Hold&id={old.Id}", new() { ["Reason"] = "Probíhající řízení (syntetické)" }, tokenFrom: "/Admin/Retention");
        var held = (await app.GetCaseAsync(old.Id))!;
        Assert.True(held.RetentionHold);
        Assert.DoesNotContain(old.Id, await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().Candidates().Select(c => c.Id).ToListAsync()));
        var ev = Assert.Single(await app.AuditForCaseAsync(old.Id), e => e.Action == AuditService.Actions.RetentionHoldChanged);
        Assert.DoesNotContain("řízení", ev.Detail);

        await admin.PostFormAsync($"/Admin/Retention?handler=Release&id={old.Id}", new(), tokenFrom: "/Admin/Retention");
        Assert.False((await app.GetCaseAsync(old.Id))!.RetentionHold);
    }

    [Fact]
    public async Task Vymaz_je_ve_vychozim_stavu_vypnuty_a_nic_nesmaze()
    {
        var c = await app.SubmittedCaseAsync();
        var (_, admin) = await app.AdminAsync();
        Assert.DoesNotContain("handler=Purge", await admin.GetStringAsync("/Admin/Retention?stav=kandidati"));

        var res = await admin.PostFormAsync($"/Admin/Retention?handler=Purge&id={c.Id}", new() { ["Confirm"] = "true" }, tokenFrom: "/Admin/Retention");
        Assert.Contains("Ruční výmaz je vypnutý", await admin.GetStringAsync(res.Headers.Location!.OriginalString));
        var after = (await app.GetCaseAsync(c.Id))!;
        Assert.Null(after.PurgedAt);
        Assert.Equal(c.OffenderInfo, after.OffenderInfo);
        Assert.Equal(0, await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().PurgeAllCandidatesAsync()));
    }
}

public class AdminPurgeTests(ManualPurgeAppFactory app) : IClassFixture<ManualPurgeAppFactory>
{
    [Fact]
    public async Task Rucni_vymaz_odstrani_soubory_a_osobni_udaje_a_ponecha_technicky_zaznam()
    {
        var c = await app.SubmittedCaseAsync();
        var mmch = await app.CreateUserAsync("mmch.purge", Roles.Mmch);
        await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>()
            .SaveInfoAsync(UploadClient.Principal(mmch, Roles.Mmch), c.Id, "ESPIS-1", "Poznámka s osobním údajem", 0));
        var before = await app.Db(db => db.Cases.Include(x => x.Attachments).Include(x => x.Handover).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        var files = before.Attachments.Select(a => Path.Combine(app.StorageRoot, a.StorageKey)).Append(Path.Combine(app.StorageRoot, before.Handover!.ProtocolStorageKey)).ToList();
        Assert.All(files, f => Assert.True(File.Exists(f)));

        var (_, admin) = await app.AdminAsync();
        Assert.Contains("handler=Purge", await admin.GetStringAsync("/Admin/Retention?stav=kandidati"));
        // Bez potvrzení nic.
        await admin.PostFormAsync($"/Admin/Retention?handler=Purge&id={c.Id}", new(), tokenFrom: "/Admin/Retention");
        Assert.Null((await app.GetCaseAsync(c.Id))!.PurgedAt);

        await admin.PostFormAsync($"/Admin/Retention?handler=Purge&id={c.Id}", new() { ["Confirm"] = "true" }, tokenFrom: "/Admin/Retention");
        var after = await app.Db(db => db.Cases.Include(x => x.Attachments).Include(x => x.Handover).Include(x => x.MmchInfo).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        Assert.NotNull(after.PurgedAt);
        Assert.All(files, f => Assert.False(File.Exists(f)));
        Assert.Equal(RetentionService.Erased, after.OffenderInfo);
        Assert.Equal(RetentionService.Erased, after.Title);
        Assert.Null(after.Description);
        Assert.Equal(c.CaseNumber, after.CaseNumber);
        Assert.All(after.Attachments, a => Assert.StartsWith(RetentionService.Erased, a.OriginalFileName));
        Assert.All(after.Attachments, a => Assert.NotNull(a.Sha256));
        Assert.Null(after.MmchInfo!.Note);
        Assert.Equal("ESPIS-1", after.MmchInfo.EspisNumber);
        // Technický záznam o předání zůstává.
        Assert.Equal(before.Handover.Number, after.Handover!.Number);
        Assert.Equal(before.Handover.ProtocolSha256, after.Handover.ProtocolSha256);
        Assert.DoesNotContain(c.OffenderInfo, after.Handover.SnapshotJson);
        Assert.DoesNotContain("kamera_1", after.Handover.SnapshotJson);
        Assert.Contains(before.Handover.Number, after.Handover.SnapshotJson);
        Assert.Contains(before.Attachments.First().Sha256!, after.Handover.SnapshotJson);

        var ev = Assert.Single(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.RetentionPurged);
        Assert.Contains("ručně", ev.Detail);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.CaseSubmitted); // audit zůstává

        // MMCH: detail bez videí a protokolu, PČR detail funguje.
        var mmchClient = await app.LoggedInAsync(mmch);
        Assert.Contains("Soubory případu byly skartovány", await mmchClient.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=videa"));
        Assert.Equal(HttpStatusCode.NotFound, (await mmchClient.GetAsync($"/Mmch/Cases/{c.Id}?handler=Protocol")).StatusCode);

        // Opakovaný výmaz neprojde.
        var again = await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().PurgeManuallyAsync(UploadClient.Principal(mmch, Roles.Admin), c.Id));
        Assert.Equal(PurgeResult.NotEligible, again);
    }

    [Fact]
    public async Task Pozastaveny_ani_budouci_pripad_nelze_vymazat()
    {
        var held = await app.SubmittedCaseAsync();
        var future = await app.SubmittedCaseAsync(shredYear: DateTime.UtcNow.Year + 3);
        await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().SetHoldAsync(held.Id, true, "Syntetický důvod"));
        foreach (var id in new[] { held.Id, future.Id })
        {
            var r = await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().PurgeManuallyAsync(UploadClient.Principal(new AppUser { Id = Guid.NewGuid() }, Roles.Admin), id));
            Assert.Equal(PurgeResult.NotEligible, r);
            Assert.Null((await app.GetCaseAsync(id))!.PurgedAt);
        }
    }
}

public class AdminAutoPurgeTests(AutoPurgeAppFactory app) : IClassFixture<AutoPurgeAppFactory>
{
    [Fact]
    public async Task Automaticky_vymaz_podle_alternativniho_pravidla()
    {
        // StartOfShredYear + IncludeNotReceived: letošní nepřevzatý případ je kandidátem, příští rok ne.
        var thisYear = await app.SubmittedCaseAsync(received: false, shredYear: DateTime.UtcNow.Year);
        var nextYear = await app.SubmittedCaseAsync(shredYear: DateTime.UtcNow.Year + 1);
        var n = await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().PurgeAllCandidatesAsync());
        Assert.True(n >= 1);
        Assert.NotNull((await app.GetCaseAsync(thisYear.Id))!.PurgedAt);
        Assert.Null((await app.GetCaseAsync(nextYear.Id))!.PurgedAt);
        Assert.Contains(await app.AuditForCaseAsync(thisYear.Id), e => e.Action == AuditService.Actions.RetentionPurged && e.Detail!.Contains("automaticky"));
    }
}

public class AdminOutboxTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Fronta_avíz_ukazuje_stav_a_opakovani_bez_prijemcu_neprojde()
    {
        // Výchozí test: Smtp:Mode=None, bez příjemců → avízo Failed.
        var c = await app.SubmittedCaseAsync();
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id));
        Assert.Equal(OutboxStatus.Failed, mail.Status);

        var (_, admin) = await app.AdminAsync();
        var html = await admin.GetStringAsync("/Admin/Outbox?stav=selhalo");
        Assert.Contains(mail.Subject, html);
        Assert.Contains("Odesílání je vypnuto", html);
        Assert.Contains("nenastaveni", html);
        Assert.DoesNotContain(c.OffenderInfo, html);

        var res = await admin.PostFormAsync($"/Admin/Outbox?handler=Retry&id={mail.Id}", new(), tokenFrom: "/Admin/Outbox");
        Assert.Contains("nelze znovu zařadit", await admin.GetStringAsync(res.Headers.Location!.OriginalString));
        Assert.Equal(OutboxStatus.Failed, (await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.Id == mail.Id))).Status);
    }
}

public class AdminOutboxRetryTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    [Fact]
    public async Task Selhane_avizo_lze_znovu_zaradit_a_dorucit()
    {
        var c = await app.SubmittedCaseAsync();
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.CaseId == c.Id));
        await app.Db(db => db.OutboxEmails.Where(m => m.Id == mail.Id).ExecuteUpdateAsync(x => x
            .SetProperty(m => m.Status, OutboxStatus.Failed).SetProperty(m => m.Attempts, 20).SetProperty(m => m.LastError, "syntetická chyba")));

        var (_, admin) = await app.AdminAsync();
        await admin.PostFormAsync($"/Admin/Outbox?handler=Retry&id={mail.Id}", new(), tokenFrom: "/Admin/Outbox");
        var retried = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.Id == mail.Id));
        Assert.Equal(OutboxStatus.Pending, retried.Status);
        Assert.Equal(0, retried.Attempts);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.OutboxRetried);

        await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());
        Assert.Equal(OutboxStatus.Sent, (await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.Id == mail.Id))).Status);
    }
}
