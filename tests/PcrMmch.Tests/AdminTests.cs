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
    public static async Task<Case> SubmittedCaseAsync(this AppFactory app, bool received = true, int? shredYear = null, DateOnly? shredDate = null)
    {
        var (_, client, c) = await app.ReadyDraftAsync(files: 2);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var year = shredYear ?? shredDate?.Year ?? DateTime.UtcNow.Year - 1;
        var submittedAt = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.SubmittedAt).SingleAsync());
        var date = shredDate ?? PcrMmch.Web.Infrastructure.AppTime.ShredDate(submittedAt, year);
        await app.Db(db => db.Cases.Where(x => x.Id == c.Id).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.ShredYear, year)
            .SetProperty(p => p.ShredDate, date)
            .SetProperty(p => p.InitialShredDate, date)
            .SetProperty(p => p.Status, received ? CaseStatus.Received : CaseStatus.Submitted)));
        return (await app.GetCaseAsync(c.Id))!;
    }

    /// <summary>Dočasné heslo ze stránky (Razor kóduje znaky jako + do HTML entit, prohlížeč je zobrazí správně).</summary>
    public static string? Secret(string html) =>
        Regex.Match(html, "<div class=\"secret mono\">([^<]+)</div>") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
}

public class AdminAccessTests(AppFactory app) : IClassFixture<AppFactory>
{
    public static readonly string[] AdminPages = ["/Admin/Users", "/Admin/Users/New", "/Admin/Audit", "/Admin/Retention", "/Admin/Outbox", "/Admin/Settings"];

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
        foreach (var page in new[] { "/", "/Admin/Retention", "/Admin/Retention?stav=termin" })
        {
            var html = await admin.GetStringAsync(page);
            Assert.DoesNotContain(c.OffenderName, html);
            Assert.DoesNotContain(c.Title, html);
            Assert.DoesNotContain("kamera_1.mp4", html);
        }
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.Number).SingleAsync());
        var retention = await admin.GetStringAsync("/Admin/Retention");
        Assert.Contains(number, retention);
        Assert.DoesNotContain(c.CaseNumber, retention); // jen technické údaje
        Assert.DoesNotContain("handler=Purge", retention);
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
        Assert.Contains("avíza nedostane nikdo", html);
        Assert.DoesNotContain(c.OffenderName, html);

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
        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().FirstAsync(m => m.CaseId == c.Id));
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
