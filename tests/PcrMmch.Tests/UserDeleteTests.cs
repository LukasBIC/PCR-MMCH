using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

/// <summary>0.11.0: smazání uživatele – úplné (bez vazeb) nebo anonymizace (s vazbami).</summary>
public class UserDeleteTests(ClockAppFactory app) : IClassFixture<ClockAppFactory>
{
    private static Task<HttpResponseMessage> Delete(HttpClient admin, Guid id, string confirm) =>
        admin.PostFormAsync($"/Admin/Users/{id}?handler=Delete", new() { ["ConfirmUserName"] = confirm }, tokenFrom: $"/Admin/Users/{id}");

    [Fact]
    public async Task Uzivatel_bez_vazeb_se_smaze_uplne()
    {
        var user = await app.CreateUserAsync("smaz.bezvazeb", Roles.Pcr);
        (await app.LoggedInAsync(user)).Dispose();                 // vlastní přihlášení není vazba
        var (_, admin) = await app.AdminAsync();
        var detail = await admin.GetStringAsync($"/Admin/Users/{user.Id}");
        Assert.Contains("id=\"smazat-uzivatele\"", detail);
        Assert.Contains("smaže se úplně", detail);

        var res = await Delete(admin, user.Id, "smaz.bezvazeb");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("byl smazán", await admin.GetStringAsync(res.Headers.Location!.OriginalString));
        Assert.False(await app.Db(db => db.Users.AnyAsync(u => u.Id == user.Id)));
        var audit = await app.Db(db => db.AuditEvents.AsNoTracking().SingleAsync(e => e.Action == AuditService.Actions.UserDeleted && e.Target == "smaz.bezvazeb"));
        Assert.Contains("smazán úplně", audit.Detail);
        Assert.Contains("Uživatel smazán", await admin.GetStringAsync("/Admin/Audit"));
        Assert.Equal(HttpStatusCode.OK, (await app.CreateBrowser().LoginAsync("smaz.bezvazeb")).StatusCode);   // přihlášení selže
    }

    [Fact]
    public async Task Uzivatel_s_vazbami_se_anonymizuje_a_audit_ukaze_puvodni_login()
    {
        var (author, authorClient, c) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await authorClient.SubmitAsync(c.Id)).StatusCode);
        await app.Db(db => db.Users.Where(u => u.Id == author.Id).ExecuteUpdateAsync(x => x
            .SetProperty(u => u.Email, "autor@example.invalid").SetProperty(u => u.PhoneNumber, "+420000000000")));
        var login = author.UserName!;

        var (_, admin) = await app.AdminAsync();
        var detail = await admin.GetStringAsync($"/Admin/Users/{author.Id}");
        Assert.Contains("anonymizuje se", detail);
        Assert.Contains("založené případy", detail);

        var res = await Delete(admin, author.Id, login);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var page = await admin.GetStringAsync(res.Headers.Location!.OriginalString);
        Assert.Contains("anonymizován", page);
        Assert.DoesNotContain("id=\"smazat-uzivatele\"", page);

        var u = await app.Db(db => db.Users.AsNoTracking().SingleAsync(x => x.Id == author.Id));
        Assert.Equal(UserAdminService.DeletedPrefix + author.Id.ToString("N")[..8], u.UserName);
        Assert.Equal(UserAdminService.DeletedName, u.FullName);
        Assert.Null(u.Email);
        Assert.Null(u.PhoneNumber);
        Assert.Null(u.PasswordHash);
        Assert.False(u.IsActive);
        Assert.NotNull(u.DeletedAt);
        Assert.Equal(DateTimeOffset.MaxValue, u.LockoutEnd);
        Assert.Equal(MmchGroups.None, u.MmchGroups);
        Assert.False(await app.Db(db => db.UserRoles.AnyAsync(r => r.UserId == author.Id)));
        Assert.False(await app.Db(db => db.PasswordHistory.AnyAsync(h => h.UserId == author.Id)));
        Assert.Equal(author.Id, await app.Db(db => db.Cases.Where(x => x.Id == c.Id).Select(x => x.CreatedById).SingleAsync()));

        // Audit zachová vazbu; zobrazí se jen v auditu jako „Smazaný uživatel (původně …)“.
        var auditHtml = await admin.GetStringAsync("/Admin/Audit");
        Assert.Contains($"Smazaný uživatel (původně {login})", auditHtml);
        Assert.Contains("Uživatel anonymizován", auditHtml);
        var csv = await admin.GetStringAsync("/Admin/Audit?handler=Csv");
        Assert.Contains($"Smazaný uživatel (původně {login})", csv);
        Assert.DoesNotContain(u.UserName, await admin.GetStringAsync("/Admin/Users"));
        Assert.Contains("id=\"smazane-ucty\"", await admin.GetStringAsync("/Admin/Users"));

        // Přihlášení nejde ani starým, ani novým loginem; běžící relace skončí po kontrole security stampu.
        Assert.Equal(HttpStatusCode.OK, (await app.CreateBrowser().LoginAsync(login)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateBrowser().LoginAsync(u.UserName!)).StatusCode);
        app.Clock.Advance(TimeSpan.FromMinutes(2));
        var kicked = await authorClient.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, kicked.StatusCode);
        Assert.StartsWith("/Account/Login", kicked.Headers.Location!.PathAndQuery);

        // Smazaný účet nelze upravit, resetovat ani smazat znovu.
        var again = await Delete(admin, author.Id, u.UserName!);
        Assert.Contains("už je smazaný", await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Potvrzeni_musi_odpovidat_loginu_a_sebe_smazat_nelze()
    {
        var user = await app.CreateUserAsync("smaz.potvrzeni", Roles.Mmch);
        var (me, admin) = await app.AdminAsync();
        var res = await Delete(admin, user.Id, "SMAZ.POTVRZENI");
        Assert.Contains("napište přesně přihlašovací jméno", await res.Content.ReadAsStringAsync());
        Assert.True(await app.Db(db => db.Users.AnyAsync(u => u.Id == user.Id && u.DeletedAt == null)));

        Assert.Contains("Vlastní účet nelze smazat.", await admin.GetStringAsync($"/Admin/Users/{me.Id}"));
        var self = await Delete(admin, me.Id, me.UserName!);
        Assert.Contains("Vlastní účet nelze smazat.", await self.Content.ReadAsStringAsync());
        Assert.True(await app.Db(db => db.Users.AnyAsync(u => u.Id == me.Id && u.DeletedAt == null)));
    }
}

/// <summary>Posledního aktivního admina nelze smazat (vlastní databáze – deaktivuje ostatní adminy).</summary>
public class UserDeleteLastAdminTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Posledni_aktivni_admin_nejde_smazat()
    {
        var last = await app.CreateUserAsync("posledni.admin", Roles.Admin);
        var adminIds = await app.Db(db => (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                                           where r.Name == Roles.Admin && ur.UserId != last.Id select ur.UserId).ToListAsync());
        await app.Db(db => db.Users.Where(u => adminIds.Contains(u.Id)).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, false)));
        var actor = await app.CreateUserAsync("jiny.spravce", Roles.Pcr);   // aktér mimo počet aktivních adminů

        var r = await app.WithScopeAsync(sp => sp.GetRequiredService<UserAdminService>()
            .DeleteAsync(UploadClient.Principal(actor, Roles.Admin), last.Id, "posledni.admin"));
        Assert.False(r.Ok);
        Assert.Contains("posledního aktivního administrátora", r.Error);
        Assert.True(await app.Db(db => db.Users.AnyAsync(u => u.Id == last.Id && u.DeletedAt == null)));
    }
}
