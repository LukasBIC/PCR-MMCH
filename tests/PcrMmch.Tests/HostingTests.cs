using Microsoft.Extensions.DependencyInjection;
using System.Net;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Tests;

public class HostingTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Health_live_a_ready_vraci_200()
    {
        var client = app.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Kestrel_neposila_hlavicku_Server()
    {
        // TestServer Kestrel nepoužívá, proto se ověřuje nastavení, které Kestrel v produkci použije.
        var o = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>>().Value;
        Assert.False(o.AddServerHeader);
    }

    [Fact]
    public async Task Odpovedi_obsahuji_bezpecnostni_hlavicky()
    {
        var res = await app.CreateBrowser().GetAsync("/Account/Login");
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", res.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());
        Assert.DoesNotContain("unsafe-inline", SecurityHeaders.ContentSecurityPolicy);
    }

    [Fact]
    public async Task Stranky_neobsahuji_inline_skripty_ani_styly_ani_externi_zdroje()
    {
        var html = await app.CreateBrowser().GetStringAsync("/Account/Login");
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("style=", html);
        Assert.DoesNotContain("<style", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
    }

    [Fact]
    public async Task Prihlasovaci_cookie_je_httponly_a_samesite_strict()
    {
        var name = "cookie." + Guid.NewGuid().ToString("N")[..8];
        await app.CreateUserAsync(name, Roles.Pcr);
        var res = await app.CreateBrowser().LoginAsync(name);
        var cookie = res.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("pcrmmch.auth="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase); // jen relační cookie
    }

    [Fact]
    public async Task Neexistujici_stranka_vrati_404_s_ceskou_hlaskou()
    {
        var name = "nf." + Guid.NewGuid().ToString("N")[..8];
        await app.CreateUserAsync(name, Roles.Mmch);
        var client = app.CreateBrowser();
        await client.LoginAsync(name);
        var res = await client.GetAsync("/neexistuje");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Contains("Stránka nenalezena", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Branding_css_obsahuje_barvy_z_konfigurace()
    {
        var css = await app.CreateBrowser().GetStringAsync("/branding.css");
        Assert.Contains("--brand-primary:#5186AA;", css);
        Assert.Contains("--brand-orange:#F29400;", css);
    }

    [Theory]
    [InlineData("#5186AA", true)]
    [InlineData("#abcdef", true)]
    [InlineData("red", false)]
    [InlineData("#12345", false)]
    [InlineData("#123456;}body{display:none", false)]
    [InlineData(null, false)]
    public void Barva_se_validuje(string? color, bool valid) => Assert.Equal(valid, BrandColors.IsValid(color));

    [Fact]
    public async Task Data_Protection_klice_se_ukladaji_do_uloziste()
    {
        // Antiforgery token na přihlašovací stránce vyžaduje klíč – ten se musí uložit trvale do Storage:Root/keys.
        await app.CreateBrowser().GetTokenAsync("/Account/Login");
        var keys = Path.Combine(app.StorageRoot, "keys");
        Assert.NotEmpty(Directory.GetFiles(keys, "key-*.xml"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(keys));
    }
}

public class SecureCookieTests(SecureCookieAppFactory app) : IClassFixture<SecureCookieAppFactory>
{
    [Fact]
    public async Task Za_https_ma_prihlasovaci_cookie_priznak_secure()
    {
        await app.CreateUserAsync("secure.user", Roles.Mmch);
        var res = await app.CreateBrowser("https://localhost").LoginAsync("secure.user");
        var cookie = res.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("pcrmmch.auth="));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
    }
}

public class UnmigratedDatabaseTests(UnmigratedAppFactory app) : IClassFixture<UnmigratedAppFactory>
{
    [Fact]
    public async Task Bez_migraci_neni_aplikace_pripravena_a_sama_je_nespusti()
    {
        var client = app.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        // Opakovaný dotaz – migrace se mezitím nesmí spustit samy.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
    }
}
