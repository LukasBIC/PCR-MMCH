using System.Net;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Tests;

/// <summary>Nápověda s nastaveným kontaktem, CA a vlastním adresářem návodů (syntetické PDF).</summary>
public class HelpAppFactory : AppFactory
{
    public string GuidesDir { get; } = Path.Combine(Path.GetTempPath(), "pcrmmch-navody-" + Guid.NewGuid().ToString("N"));

    public HelpAppFactory()
    {
        Directory.CreateDirectory(GuidesDir);
        foreach (var slug in HelpGuides.Slugs.Values)
            File.WriteAllText(Path.Combine(GuidesDir, HelpGuides.FileName(slug)), $"%PDF-1.4\n% syntetický návod {slug}\n%%EOF\n");
    }

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Help:SupportName"] = "Syntetická podpora OIT",
        ["Help:SupportEmail"] = "podpora@example.invalid",
        ["Help:SupportPhone"] = "+420 000 000 999",
        ["Help:SupportHours"] = "Po–Pá 7:30–15:30",
        ["Help:RootCaName"] = "Syntetická kořenová CA",
        ["Help:RootCaUrl"] = "https://intranet.example.invalid/ca.crt",
        ["Help:RootCaFingerprint"] = "AA:BB:CC:DD",
        ["Help:GuidesPath"] = GuidesDir,
        ["Notifications:PublicBaseUrl"] = "https://zaznamy.example.invalid/",
    };

    protected override async Task AfterDropAsync()
    {
        Directory.Delete(GuidesDir, recursive: true);
        await base.AfterDropAsync();
    }
}

public class HelpTests(HelpAppFactory app) : IClassFixture<HelpAppFactory>
{
    private static readonly string[] RoleSections = ["id=\"pcr\"", "id=\"mmch\"", "id=\"admin\""];

    [Fact]
    public async Task Nepřihlaseny_vidi_prihlaseni_caste_dotazy_a_kontakt_ale_ne_obsah_roli()
    {
        var login = await app.CreateBrowser().GetStringAsync("/Account/Login");
        Assert.Contains("href=\"/Napoveda#prihlaseni\"", login);

        var res = await app.CreateBrowser().GetAsync("/Napoveda");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("id=\"prihlaseni\"", html);
        Assert.Contains("id=\"caste-dotazy\"", html);
        Assert.Contains("id=\"podpora\"", html);
        Assert.All(RoleSections, s => Assert.DoesNotContain(s, html));
        Assert.DoesNotContain("id=\"navod-pdf\"", html);
        Assert.DoesNotContain("id=\"navod-ikona\"", html);
        Assert.DoesNotContain("id=\"navod-ikona\"", login);
        Assert.DoesNotContain("class=\"sidebar\"", html);                 // bez menu aplikace

        // Údaje z konfigurace: kontakt, CA, adresa, limity a formáty, zámek účtu.
        Assert.Contains("Syntetická podpora OIT", html);
        Assert.Contains("href=\"mailto:podpora@example.invalid\"", html);
        Assert.Contains("420 000 000 999", html);                      // „+“ kóduje HtmlEncoder jako entitu
        Assert.Contains("Po–Pá 7:30–15:30", html);
        Assert.Contains("„Syntetická kořenová CA“", html);
        Assert.Contains("href=\"https://intranet.example.invalid/ca.crt\"", html);
        Assert.Contains("AA:BB:CC:DD", html);
        Assert.Contains("https://zaznamy.example.invalid", html);
        Assert.Contains("MP4, MOV, AVI, MKV, ZIP, DAV", html);
        Assert.Contains("přehrávačem Dahua (Smart Player)", html);
        Assert.Contains("4 GB", html);
        Assert.Contains("16 GB", html);
        Assert.Contains("Po 5 neúspěšných pokusech se účet na 15 minut zablokuje", html);
        Assert.Contains("Policie České republiky (PČR)", html);
        Assert.Contains("Magistrát města Chomutova (MMCH)", html);
    }

    [Theory]
    [InlineData(Roles.Pcr, "pcr", "Profil předávajícího", "Údaje o záznamu")]
    [InlineData(Roles.Mmch, "mmch", "Potvrdit převzetí", "Obecné a ostatní přestupky")]
    [InlineData(Roles.Admin, "admin", "nemá přístup k obsahu případů", "Fronta avíz")]
    public async Task Prihlaseny_vidi_jen_cast_sve_role_ikonu_a_navod(string role, string slug, string text1, string text2)
    {
        var user = await app.CreateUserAsync($"napoveda.{slug}", role);
        var client = await app.LoggedInAsync(user);
        var home = await client.GetStringAsync("/");
        Assert.Contains($"id=\"napoveda-ikona\" href=\"/Napoveda#{slug}\"", home);
        // Vedle „?“ stejně velké tlačítko pro stažení návodu vlastní role (0.11.1).
        Assert.Contains($"<a class=\"btn btn-sm btn-icon help-link\" id=\"navod-ikona\" href=\"/Napoveda/Navod/{slug}\" title=\"Stáhnout návod PDF\" download>", home);

        var html = await client.GetStringAsync("/Napoveda");
        Assert.Contains($"id=\"{slug}\"", html);
        Assert.All(RoleSections.Where(s => s != $"id=\"{slug}\""), s => Assert.DoesNotContain(s, html));
        Assert.Contains(text1, html);
        Assert.Contains(text2, html);
        Assert.Contains("id=\"caste-dotazy\"", html);
        Assert.Contains("class=\"sidebar\"", html);
        Assert.Contains($"id=\"navod-pdf\" href=\"/Napoveda/Navod/{slug}\"", html);

        // Návod vlastní role ke stažení, cizí role 404.
        foreach (var (otherRole, otherSlug) in HelpGuides.Slugs)
        {
            var res = await client.GetAsync($"/Napoveda/Navod/{otherSlug}");
            if (otherRole == role)
            {
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                Assert.Equal("application/pdf", res.Content.Headers.ContentType?.MediaType);
                var label = slug switch { "pcr" => "PCR", "mmch" => "MMCH", _ => "Admin" };
                Assert.Equal($"Navod-{label}-v{AppVersion.Version}.pdf", res.Content.Headers.ContentDisposition?.FileNameStar ?? res.Content.Headers.ContentDisposition?.FileName);
                Assert.Contains($"syntetický návod {slug}", await res.Content.ReadAsStringAsync());
            }
            else
                Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Napoveda/Navod/neexistuje")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Napoveda/Navod/..%2Fnavod-pcr")).StatusCode);
    }

    [Fact]
    public async Task Navod_neni_dostupny_bez_prihlaseni()
    {
        foreach (var slug in HelpGuides.Slugs.Values)
        {
            var res = await app.CreateBrowser().GetAsync($"/Napoveda/Navod/{slug}");
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Contains("/Account/Login", res.Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task Uzivatel_s_docasnym_heslem_napovedu_otevre_ale_jen_obecnou_cast()
    {
        var user = await app.CreateUserAsync("napoveda.docasne", Roles.Mmch, mustChangePassword: true);
        var client = await app.LoggedInAsync(user);
        var res = await client.GetAsync("/Napoveda");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("id=\"prihlaseni\"", html);
        Assert.All(RoleSections, s => Assert.DoesNotContain(s, html));
        Assert.DoesNotContain("id=\"navod-pdf\"", html);
        Assert.DoesNotContain("id=\"navod-ikona\"", html);
        Assert.DoesNotContain("id=\"navod-ikona\"", await client.GetStringAsync("/Account/ChangePassword"));
        // Ostatní stránky dál přesměrují na změnu hesla.
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Mmch/Cases")).StatusCode);
    }
}

public class HelpDefaultsTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Bez_nastaveni_podpory_odkaze_na_spravce_a_nezobrazi_odkaz_na_CA()
    {
        var html = await app.CreateBrowser().GetStringAsync("/Napoveda");
        Assert.Contains("Kontakt na podporu zatím není nastaven", html);
        Assert.Contains("interní certifikační autoritou", html);
        Assert.DoesNotContain("stáhnout certifikát kořenové CA", html);
        Assert.DoesNotContain("id=\"ca-otisk\"", html);
    }

    [Theory]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("/relativni/ca.crt", null)]
    [InlineData("ftp://example.invalid/ca.crt", null)]
    [InlineData("https://example.invalid/ca.crt", "https://example.invalid/ca.crt")]
    public void Odkaz_na_CA_jen_http_https(string url, string? expected) =>
        Assert.Equal(expected, new HelpOptions { RootCaUrl = url }.SafeRootCaUrl);

    [Theory]
    [InlineData(Roles.Pcr, "PČR", "MMCH", "Navod-PCR-v")]
    [InlineData(Roles.Mmch, "PČR", "MMCH", "Navod-MMCH-v")]
    [InlineData(Roles.Admin, "PČR", "MMCH", "Navod-Admin-v")]
    [InlineData(Roles.Pcr, "MP Ústí", "MM Ústí n. L.", "Navod-MPUsti-v")]
    [InlineData(Roles.Mmch, "MP Ústí", "MM Ústí n. L.", "Navod-MMUstinL-v")]
    public void Nazev_staženého_navodu_podle_role_a_verze(string role, string sender, string recipient, string prefix)
    {
        var name = HelpGuides.DownloadName(role, new BrandingOptions { SenderShort = sender, RecipientShort = recipient });
        Assert.Equal($"{prefix}{AppVersion.Version}.pdf", name);
        Assert.Matches("^[A-Za-z0-9.-]+$", name);
    }

}

public class OtherCityHelpTests(OtherCityHelpFactory app) : IClassFixture<OtherCityHelpFactory>
{
    [Fact]
    public async Task Nazvy_organizaci_a_limity_jdou_z_konfigurace()
    {
        var html = await app.CreateBrowser().GetStringAsync("/Napoveda");
        Assert.Contains("Magistrát Syntetického města (MMCH)", html);
        // Seznam přípon z konfigurace výchozí seznam nahrazuje.
        Assert.Contains("Formáty MP4, MOV.", html);
        Assert.DoesNotContain("AVI", html);
        Assert.DoesNotContain("Dahua", html);   // .dav není v konfigurovaném seznamu
        Assert.Contains("500 MB", html);
        Assert.Contains("1 GB", html);
    }
}

public class OtherCityHelpFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Branding:RecipientName"] = "Magistrát Syntetického města",
        ["Storage:AllowedExtensions:0"] = ".mp4",
        ["Storage:AllowedExtensions:1"] = ".mov",
        ["Storage:MaxFileSizeMb"] = "500",
        ["Storage:MaxCaseSizeMb"] = "1024",
    };
}

/// <summary>Návody přibalené v image (src/PcrMmch.Web/Help, generuje deploy/tools/navody/generate.sh).</summary>
public class BundledGuidesTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Theory]
    [InlineData("pcr", "Návod pro uživatele PČR", "Krok 1 – Údaje o případu")]
    [InlineData("mmch", "Návod pro pracovníky MMCH", "Změna data skartace")]
    [InlineData("admin", "Návod pro administrátora", "Uživatelé a role")]
    public void Navod_je_platne_PDF_s_titulni_stranou_verzi_a_kroky(string slug, string title, string chapter)
    {
        var file = Path.Combine(AppContext.BaseDirectory, HelpGuides.BundledDir, HelpGuides.FileName(slug));
        Assert.True(File.Exists(file), $"Chybí {file} – spusťte deploy/tools/navody/generate.sh");
        using var doc = UglyToad.PdfPig.PdfDocument.Open(file);
        Assert.InRange(doc.NumberOfPages, 5, 40);
        var cover = doc.GetPage(1).Text;
        Assert.Contains(title, cover);
        Assert.Contains("Verze aplikace", cover);
        Assert.Contains("Datum vydání návodu", cover);
        Assert.Contains("syntetická", cover);
        Assert.Contains(chapter, string.Concat(doc.GetPages().Select(p => p.Text)));
        Assert.Equal(title + " – Předávání videozáznamů", doc.Information.Title);
        Assert.Contains($"verze {PcrMmch.Web.Infrastructure.AppVersion.Version.Split('.')[0]}.", doc.Information.Keywords);
    }

    /// <summary>Návody 0.11.0: pravidla hesla (všechny role), mazání uživatelů a příjemci avíz podle skupin (admin).</summary>
    [Theory]
    [InlineData("pcr", "3 ze 4 skupin")]
    [InlineData("mmch", "posledních 5 hesel")]
    [InlineData("admin", "Smazat uživatele")]
    [InlineData("admin", "příjemce avíz podle skupin")]
    public void Navod_popisuje_novinky_0_11(string slug, string text)
    {
        var file = Path.Combine(AppContext.BaseDirectory, HelpGuides.BundledDir, HelpGuides.FileName(slug));
        using var doc = UglyToad.PdfPig.PdfDocument.Open(file);
        var all = string.Join(" ", doc.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        Assert.Contains(text, all);
    }

    [Fact]
    public async Task Prihlaseny_stahne_pribaleny_navod_sve_role()
    {
        var user = await app.CreateUserAsync("navod.pribaleny", Roles.Mmch);
        var client = await app.LoggedInAsync(user);
        Assert.Contains("id=\"navod-pdf\" href=\"/Napoveda/Navod/mmch\"", await client.GetStringAsync("/Napoveda"));
        var res = await client.GetAsync("/Napoveda/Navod/mmch");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Napoveda/Navod/pcr")).StatusCode);
    }
}
