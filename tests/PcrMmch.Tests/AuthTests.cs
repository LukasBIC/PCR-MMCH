using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Pages.Account;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

public class AuthTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static string Unique(string prefix) => $"{prefix}.{Guid.NewGuid():N}"[..20];

    [Theory]
    [InlineData("/")]
    [InlineData("/Index")]
    [InlineData("/Account/ChangePassword")]
    public async Task Neprihlaseny_uzivatel_je_presmerovan_na_prihlaseni(string url)
    {
        var res = await app.CreateBrowser().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("/Account/Login", res.Headers.Location!.PathAndQuery);
    }

    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/health/live")]
    [InlineData("/branding.css")]
    [InlineData("/branding/logo")]
    [InlineData("/css/app.css")]
    public async Task Verejne_adresy_jsou_dostupne_bez_prihlaseni(string url)
    {
        var res = await app.CreateBrowser().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Prihlaseni_bez_antiforgery_tokenu_je_odmitnuto()
    {
        var client = app.CreateBrowser();
        await client.GetAsync("/Account/Login");
        var res = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.UserName"] = "kdokoli", ["Input.Password"] = "cokoli",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Spatne_heslo_vrati_obecnou_hlasku_a_zapise_audit()
    {
        var name = Unique("pcr");
        await app.CreateUserAsync(name, Roles.Pcr);
        var res = await app.CreateBrowser().LoginAsync(name, "Uplne-Spatne-Heslo-1");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(LoginModel.FailedMessage, await res.Content.ReadAsStringAsync());

        var audit = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents
            .Where(a => a.Target == name).ToListAsync());
        var ev = Assert.Single(audit);
        Assert.Equal(AuditService.Actions.LoginFailed, ev.Action);
        Assert.False(ev.Success);
        Assert.Equal("invalid_credentials", ev.Detail);
    }

    [Fact]
    public async Task Neexistujici_uzivatel_dostane_stejnou_hlasku()
    {
        var res = await app.CreateBrowser().LoginAsync("neexistuje.nikdy", "Nejake-Heslo-123");
        Assert.Contains(LoginModel.FailedMessage, await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Zadane_jmeno_neexistujiciho_uctu_se_do_auditu_neulozi()
    {
        // Typický omyl: heslo vepsané do pole se jménem. Audit je neměnný, takže se tam nesmí dostat.
        var typed = "Moje-Tajne-Heslo-" + Guid.NewGuid().ToString("N")[..8];
        await app.CreateBrowser().LoginAsync(typed, "cokoli-dalsiho-123");

        var events = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking()
            .Where(a => a.Action == AuditService.Actions.LoginFailed).ToListAsync());
        Assert.DoesNotContain(events, e => (e.Target ?? "").Contains(typed) || (e.Detail ?? "").Contains(typed) || e.UserName.Contains(typed));
        Assert.Contains(events, e => e.Target == LoginModel.UnknownAccountTarget && e.UserName == "anonymous");
    }

    [Fact]
    public async Task Po_peti_neuspesnych_pokusech_je_ucet_zablokovan_i_pro_spravne_heslo()
    {
        var name = Unique("mmch");
        await app.CreateUserAsync(name, Roles.Mmch);
        var client = app.CreateBrowser();
        for (var i = 0; i < 5; i++)
            await client.LoginAsync(name, "Spatne-Heslo-Pokus-" + i);

        var res = await client.LoginAsync(name);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode); // zůstává na přihlášení
        Assert.Contains(LoginModel.FailedMessage, await res.Content.ReadAsStringAsync());

        using var scope = app.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(name);
        Assert.True(user!.LockoutEnd > DateTimeOffset.UtcNow);
        var last = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents
            .Where(a => a.Target == name).OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("locked_out", last.Detail);
    }

    [Fact]
    public async Task Deaktivovany_ucet_se_neprihlasi()
    {
        var name = Unique("pcr");
        await app.CreateUserAsync(name, Roles.Pcr, active: false);
        var res = await app.CreateBrowser().LoginAsync(name);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(LoginModel.FailedMessage, await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Docasne_heslo_vynuti_zmenu_hesla_pred_pristupem_do_aplikace()
    {
        var name = Unique("pcr");
        await app.CreateUserAsync(name, Roles.Pcr, mustChangePassword: true);
        var client = app.CreateBrowser();

        var login = await client.LoginAsync(name);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/Account/ChangePassword", login.Headers.Location!.OriginalString);

        var home = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
        Assert.Equal("/Account/ChangePassword", home.Headers.Location!.OriginalString);

        // Stejné heslo jako současné neprojde.
        var same = await client.PostFormAsync("/Account/ChangePassword", new()
        {
            ["Input.CurrentPassword"] = AppFactory.TestPassword,
            ["Input.NewPassword"] = AppFactory.TestPassword,
            ["Input.ConfirmPassword"] = AppFactory.TestPassword,
        });
        Assert.Contains("musí lišit", await same.Content.ReadAsStringAsync());

        const string newPassword = "Nove-Synteticke-Heslo-42";
        var change = await client.PostFormAsync("/Account/ChangePassword", new()
        {
            ["Input.CurrentPassword"] = AppFactory.TestPassword,
            ["Input.NewPassword"] = newPassword,
            ["Input.ConfirmPassword"] = newPassword,
        });
        Assert.Contains("Heslo bylo změněno", await change.Content.ReadAsStringAsync());

        var after = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);

        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByNameAsync(name);
        Assert.False(user!.MustChangePassword);
        Assert.True(await users.CheckPasswordAsync(user, newPassword));
        Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents
            .AnyAsync(a => a.Action == AuditService.Actions.PasswordChanged && a.UserId == user.Id));
    }

    [Theory]
    [InlineData(Roles.Admin, "Správa systému", true)]
    [InlineData(Roles.Pcr, "Pracovní prostor PČR", false)]
    [InlineData(Roles.Mmch, "Přehled přijatých případů", false)]
    public async Task Prehled_odpovida_roli(string role, string heading, bool seesUserStats)
    {
        var name = Unique(role.ToLowerInvariant());
        await app.CreateUserAsync(name, role);
        var client = app.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await client.LoginAsync(name)).StatusCode);

        var html = await client.GetStringAsync("/");
        Assert.Contains($"<h2>{heading}</h2>", html);
        Assert.Equal(seesUserStats, html.Contains("Aktivní uživatelé"));
    }

    [Fact]
    public async Task Odhlaseni_ukonci_relaci_a_zapise_audit()
    {
        var name = Unique("mmch");
        var user = await app.CreateUserAsync(name, Roles.Mmch);
        var client = app.CreateBrowser();
        await client.LoginAsync(name);

        var res = await client.PostFormAsync("/Account/Logout", [], tokenFrom: "/");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
        Assert.True(await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents
            .AnyAsync(a => a.Action == AuditService.Actions.Logout && a.UserId == user.Id)));
    }

    [Fact]
    public async Task Prihlaseni_neprijme_externi_navratovou_adresu()
    {
        var name = Unique("pcr");
        await app.CreateUserAsync(name, Roles.Pcr);
        var client = app.CreateBrowser();
        var res = await client.PostFormAsync("/Account/Login?ReturnUrl=https%3A%2F%2Fevil.example%2F", new()
        {
            ["Input.UserName"] = name, ["Input.Password"] = AppFactory.TestPassword,
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/", res.Headers.Location!.OriginalString);
    }
}
