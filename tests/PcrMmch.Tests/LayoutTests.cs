using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Tests;

public class LayoutTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Health_live_vraci_verzi()
    {
        var res = await app.CreateBrowser().GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", json.RootElement.GetProperty("status").GetString());
        // Verze z csproj (<Version>), ne natvrdo – při vydání se mění jen csproj.
        var csproj = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/PcrMmch.Web/PcrMmch.Web.csproj"));
        var expected = Regex.Match(csproj, "<Version>([^<]+)</Version>").Groups[1].Value;
        Assert.Matches(@"^\d+\.\d+\.\d+$", expected);
        Assert.Equal(expected, json.RootElement.GetProperty("version").GetString());
        Assert.StartsWith("verze " + expected, json.RootElement.GetProperty("display").GetString());
    }

    [Fact]
    public async Task Verze_a_copyright_jsou_na_prihlaseni_strankach_bez_menu_i_v_aplikaci()
    {
        var login = await app.CreateBrowser().GetStringAsync("/Account/Login");
        Assert.Contains(AppVersion.Display, login);
        Assert.Contains("© OIT MMCH 2026", login);
        Assert.Single(Regex.Matches(login, "class=\"app-footer\""));

        var user = await app.CreateUserAsync("layout.pcr", Roles.Pcr);
        var client = await app.LoggedInAsync(user);
        foreach (var page in new[] { "/", "/Pcr/Cases", "/Account/ChangePassword" })
        {
            var html = await client.GetStringAsync(page);
            Assert.Contains(AppVersion.Display, html);
            Assert.Contains("© OIT MMCH 2026", html);
        }
    }

    [Fact]
    public async Task Prehled_PCR_bez_duplicitniho_pruhu_a_upozorneni_v_kroku_3()
    {
        var pcr = await app.CreateUserAsync("layout.banner.pcr", Roles.Pcr);
        var client = await app.LoggedInAsync(pcr);
        var home = await client.GetStringAsync("/");
        Assert.DoesNotContain("pcr-banner", home);
        Assert.DoesNotContain("Založit případ", home);
        Assert.Contains("Nové předání", home);

        Assert.Contains("<h1>Nové předání</h1>", await client.GetStringAsync("/Pcr/Cases/New"));

        var c = await app.SeedCaseAsync(pcr, CaseStatus.Draft, AttachmentStatus.Complete);
        var review = await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Review");
        Assert.Contains("Po odeslání již nelze předané údaje ani soubory měnit", review);
        // V průvodci je v menu zvýrazněné „Nové předání“.
        foreach (var step in new[] { "Edit", "Videos", "Review" })
        {
            var html = step == "Review" ? review : await client.GetStringAsync($"/Pcr/Cases/{c.Id}/{step}");
            Assert.Contains("<a href=\"/Pcr/Cases/New\" class=\"active\" aria-current=\"page\" title=\"Nové předání\">", html);
        }
    }

    [Fact]
    public async Task Hlavicka_panelu_bez_loga_ma_ikonu_aplikace_a_smer_predani()
    {
        var pcr = await app.CreateUserAsync("layout.hlavicka.pcr", Roles.Pcr);
        var home = await (await app.LoggedInAsync(pcr)).GetStringAsync("/");
        Assert.Contains("class=\"brand-icon\"", home);
        Assert.DoesNotContain("brand-logo", home);
        Assert.Contains("Policie ČR → Magistrát města Chomutova", home);
        Assert.DoesNotContain("PŘIJÍMAJÍCÍ ORGANIZACE", home);
        Assert.DoesNotContain("municipality", home);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Admin/Retention")]
    [InlineData("/Admin/Outbox")]
    [InlineData("/Admin/Audit")]
    [InlineData("/Admin/Users")]
    public async Task Administrace_nezobrazuje_technicke_konfiguracni_klice(string url)
    {
        var (_, admin) = await app.AdminAsync();
        var html = await admin.GetStringAsync(url);
        foreach (var key in new[] { "Notifications:", "Retention:", "Smtp:", "SMTP_MODE", "EligibleFrom", "<code>" })
            Assert.DoesNotContain(key, html);
    }

    [Theory]
    [InlineData("user.created", "role=Mmch; zdroj=web", "Uživatel MMCH · administrace")]
    [InlineData("admin.bootstrapped", "role=Admin; zdroj=cli", "Administrátor · příkazová řádka na serveru")]
    [InlineData("user.role_changed", "Pcr→Mmch", "Uživatel PČR → Uživatel MMCH")]
    [InlineData("user.role_changed", "žádná→Admin", "bez role → Administrátor")]
    [InlineData("user.password_reset", null, "nové dočasné heslo, změna při přihlášení")]
    public void Zmeny_uctu_na_prehledu_jsou_cesky(string action, string? detail, string expected) =>
        Assert.Equal(expected, PcrMmch.Web.Infrastructure.AuditDisplay.AccountChangeDetail(action, detail, new PcrMmch.Web.Infrastructure.BrandingOptions()));

    [Fact]
    public async Task Styly_pouzivaji_rem_a_zakladni_velikost_prohlizece()
    {
        var html = await app.CreateBrowser().GetStringAsync("/Account/Login");
        var href = Regex.Match(html, "href=\"(/css/app[^\"]*\\.css)\"").Groups[1].Value;
        var css = await app.CreateBrowser().GetStringAsync(href);
        Assert.Contains("html{font-size:100%}", css);
        Assert.DoesNotMatch(@"font-size:\s*\d+(\.\d+)?px", css);
        // Žádná velikost písma pod 14 px (0,875 rem), kromě záměrného font-size:0.
        foreach (Match m in Regex.Matches(css, @"font-size:\s*(\d*\.?\d+)rem"))
            Assert.True(double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 0.875, m.Value);
    }

    [Theory]
    [InlineData("0.1.0+8577c84e1f2a3b4c5d6e7f8091a2b3c4d5e6f708", null, "0.1.0", "8577c84e1f2a")]
    [InlineData("0.1.0+dev", null, "0.1.0", "dev")]
    [InlineData("0.1.0", "abcdef0123456789", "0.1.0", "abcdef012345")]
    [InlineData("0.1.0+unknown", null, "0.1.0", null)]
    [InlineData("1.2.3", null, "1.2.3", null)]
    public void Parsovani_verze(string informational, string? env, string version, string? revision)
    {
        var v = AppVersion.Parse(informational, env);
        Assert.Equal(version, v.Version);
        Assert.Equal(revision, v.Revision);
        Assert.Equal(revision is null ? $"verze {version}" : $"verze {version} ({revision})", AppVersion.Format(v));
    }
}

public class OtherCityLayoutTests(OtherCityAppFactory app) : IClassFixture<OtherCityAppFactory>
{
    [Fact]
    public async Task Copyright_jde_zmenit_konfiguraci()
    {
        var login = await app.CreateBrowser().GetStringAsync("/Account/Login");
        Assert.Contains("© Syntetické město 2027", login);
        Assert.DoesNotContain("OIT MMCH", login);
    }

    [Fact]
    public async Task Hlavicka_panelu_ukazuje_logo_a_nazvy_z_konfigurace()
    {
        var user = await app.CreateUserAsync("jinemesto.hlavicka", Roles.Mmch);
        var home = await (await app.LoggedInAsync(user)).GetStringAsync("/");
        Assert.Contains("<span class=\"brand-logo-box\"><img class=\"brand-logo\" src=\"/branding/logo\"", home);
        Assert.DoesNotContain("class=\"brand-icon\"", home);
        Assert.Contains("Policie Synt → Magistrát Syntetického města", home);
        var logo = await app.CreateBrowser().GetAsync("/branding/logo");
        Assert.Equal("image/svg+xml", logo.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Syntetický znak", await logo.Content.ReadAsStringAsync());
    }
}
