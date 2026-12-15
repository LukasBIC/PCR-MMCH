using System.Net;
using PcrMmch.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Domain;

namespace PcrMmch.Tests;

/// <summary>Odkaz z avíza → přihlášení MMCH → detail (celá cesta jako v prohlížeči, přesměrování ručně).</summary>
public class AvizoLinkTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static async Task<(HttpResponseMessage Last, List<string> Trail)> FollowAsync(HttpClient b, HttpResponseMessage res)
    {
        var trail = new List<string>();
        for (var i = 0; i < 10 && res.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.SeeOther; i++)
        {
            var loc = res.Headers.Location!.ToString();
            trail.Add(loc);
            res = await b.GetAsync(loc);
        }
        return (res, trail);
    }

    private static string Hidden(string html, string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html, $"name=\"{System.Text.RegularExpressions.Regex.Escape(name)}\"[^>]*value=\"([^\"]*)\"");
        if (!m.Success) m = System.Text.RegularExpressions.Regex.Match(html, $"value=\"([^\"]*)\"[^>]*name=\"{System.Text.RegularExpressions.Regex.Escape(name)}\"");
        return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    /// <summary>Odešle přihlašovací formulář ze stránky tak, jak ho vykreslila (včetně skrytého ReturnUrl).</summary>
    private static async Task<HttpResponseMessage> SubmitLoginFormAsync(HttpClient b, string loginUrl, string userName)
    {
        var html = await b.GetStringAsync(loginUrl);
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Hidden(html, "__RequestVerificationToken"),
            ["ReturnUrl"] = Hidden(html, "ReturnUrl"),
            ["Input.UserName"] = userName,
            ["Input.Password"] = AppFactory.TestPassword,
        };
        return await b.PostAsync(loginUrl, new FormUrlEncodedContent(form));
    }

    [Theory]
    [InlineData(OffenseKind.Traffic)]
    [InlineData(OffenseKind.General)]
    public async Task Odkaz_z_aviza_prihlaseni_MMCH_a_detail(OffenseKind kind)
    {
        var pcr = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var mmch = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        var c = await app.SeedCaseAsync(pcr, kind, CaseStatus.Submitted, AttachmentStatus.Complete);
        var link = $"/Mmch/Cases/{c.Id}";

        var b = app.CreateBrowser();
        var res = await b.GetAsync(link);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var login = res.Headers.Location!.PathAndQuery;
        Assert.StartsWith("/Account/Login?ReturnUrl=", login);

        res = await SubmitLoginFormAsync(b, login, mmch.UserName!);
        var (last, trail) = await FollowAsync(b, res);
        Assert.True(last.StatusCode == HttpStatusCode.OK, $"{last.StatusCode}: {string.Join(" → ", trail)}");
        Assert.Equal(link, trail.Last());
        Assert.Contains(c.CaseNumber, await last.Content.ReadAsStringAsync());
    }
}

/// <summary>Stránka „Přístup odepřen“: kdo je přihlášen, pro koho je stránka, přihlášení jiného uživatele s návratem.</summary>
public class AccessDeniedPageTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<(AppUser Pcr, AppUser Mmch, Case Case)> SetupAsync()
    {
        var pcr = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var mmch = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        var c = await app.SeedCaseAsync(pcr, OffenseKind.Traffic, CaseStatus.Submitted, AttachmentStatus.Complete);
        return (pcr, mmch, c);
    }

    private static async Task<int> DeniedCountAsync(AppFactory app, Guid userId) =>
        await app.Db(db => db.AuditEvents.CountAsync(a => a.UserId == userId && a.Action == PcrMmch.Web.Services.AuditService.Actions.AccessDenied));

    [Fact]
    public async Task PCR_na_odkazu_z_aviza_vidi_komu_je_stranka_urcena_a_prihlasi_se_jako_MMCH_s_navratem_na_detail()
    {
        var (pcr, mmch, c) = await SetupAsync();
        var link = $"/Mmch/Cases/{c.Id}";
        var b = await app.LoggedInAsync(pcr);

        var res = await b.GetAsync(link);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var denied = res.Headers.Location!.PathAndQuery;
        Assert.StartsWith("/Account/AccessDenied?ReturnUrl=", denied);
        var html = await b.GetStringAsync(denied);
        Assert.Contains($"Jste přihlášen jako <strong>{pcr.FullName} ({pcr.UserName})</strong> (Uživatel PČR).", html);
        Assert.Contains("Tato stránka je určena pro <strong>uživatele MMCH</strong>.", html);
        Assert.Contains("Přihlásit se jako jiný uživatel", html);
        Assert.DoesNotContain("class=\"sidebar", html);                    // bez menu
        Assert.Equal(1, await DeniedCountAsync(app, pcr.Id));

        // „Přihlásit se jako jiný uživatel“ = odhlášení s návratovou adresou.
        res = await b.PostFormAsync("/Account/Logout", new() { ["returnUrl"] = link }, tokenFrom: denied);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var login = res.Headers.Location!.ToString();
        Assert.Equal("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(link), login);

        res = await b.PostFormAsync(login, new() { ["ReturnUrl"] = link, ["Input.UserName"] = mmch.UserName!, ["Input.Password"] = AppFactory.TestPassword });
        Assert.Equal(link, res.Headers.Location!.ToString());
        var detail = await b.GetAsync(link);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Contains(c.CaseNumber, await detail.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Produkční chyba (0.8.0): stará záložka „Přístup odepřen“ (z dřívějšího pokusu uživatele PČR) se po přihlášení
    /// uživatele MMCH znovu načetla, zapsala odepření a nepustila dál. Nově přesměruje na původní stránku.
    /// </summary>
    [Fact]
    public async Task Stara_stranka_pristup_odepren_po_prihlaseni_opravneneho_uzivatele_presmeruje_na_detail_bez_auditu()
    {
        var (_, mmch, c) = await SetupAsync();
        var link = $"/Mmch/Cases/{c.Id}";
        var stale = "/Account/AccessDenied?ReturnUrl=" + Uri.EscapeDataString(link);

        var anon = app.CreateBrowser();
        var res = await anon.GetAsync(stale);                                   // nepřihlášený → přihlášení s cílem
        Assert.Equal("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(link), res.Headers.Location!.ToString());

        var b = await app.LoggedInAsync(mmch);
        res = await b.GetAsync(stale);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(link, res.Headers.Location!.ToString());
        Assert.Equal(0, await DeniedCountAsync(app, mmch.Id));

        // Přihlášení, jehož ReturnUrl je stránka „Přístup odepřen“, vede rovnou na detail.
        var b2 = app.CreateBrowser();
        res = await b2.PostFormAsync("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(stale),
            new() { ["ReturnUrl"] = stale, ["Input.UserName"] = mmch.UserName!, ["Input.Password"] = AppFactory.TestPassword },
            tokenFrom: "/Account/Login");
        Assert.Equal(link, res.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await b2.GetAsync(link)).StatusCode);
    }

    [Theory]
    [InlineData("https://zly.example.invalid/Mmch")]
    [InlineData("//zly.example.invalid/Mmch")]
    [InlineData("/Account/Logout")]
    public async Task Navrat_po_odhlaseni_jen_na_lokalni_adresu(string returnUrl)
    {
        var (pcr, _, _) = await SetupAsync();
        var b = await app.LoggedInAsync(pcr);
        var res = await b.PostFormAsync("/Account/Logout", new() { ["returnUrl"] = returnUrl }, tokenFrom: "/");
        Assert.Equal("/Account/Login", res.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Admin_na_strance_MMCH_vidi_ze_je_urcena_pro_MMCH()
    {
        var (pcr, _, c) = await SetupAsync();
        var admin = await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin);
        var b = await app.LoggedInAsync(admin);
        var res = await b.GetAsync($"/Mmch/Cases/{c.Id}");
        var html = await b.GetStringAsync(res.Headers.Location!.PathAndQuery);
        Assert.Contains("(Administrátor)", html);
        Assert.Contains("Tato stránka je určena pro <strong>uživatele MMCH</strong>.", html);
    }
}
