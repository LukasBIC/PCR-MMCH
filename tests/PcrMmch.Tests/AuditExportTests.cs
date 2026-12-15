using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

/// <summary>Export CSV a tisková verze auditu: filtry, všechny stránky, formát pro český Excel, injection, audit, oprávnění.</summary>
public class AuditExportTests(AppFactory app) : IClassFixture<AppFactory>
{
    /// <summary>Syntetické auditní události jednoho „uživatele“ (INSERT je povolený, UPDATE/DELETE ne).</summary>
    private async Task<string> SeedAsync(int count, Func<int, AuditEvent, AuditEvent>? shape = null)
    {
        var user = $"synt.audit.{Guid.NewGuid():N}"[..24];
        await app.Db(db =>
        {
            for (var i = count - 1; i >= 0; i--)                  // od nejstarší: ID roste s časem jako v provozu
            {
                var e = new AuditEvent { At = DateTimeOffset.UtcNow.AddMinutes(-i), UserName = user, Action = AuditService.Actions.CaseViewed, Target = $"PRE-SYNT-{i:D6}", IpAddress = "::ffff:10.0.0.9" };
                db.AuditEvents.Add(shape?.Invoke(i, e) ?? e);
            }
            return db.SaveChangesAsync();
        });
        return user;
    }

    private static List<string[]> ParseCsv(string text) =>
        text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Matches(l, "\"((?:[^\"]|\"\")*)\"").Select(m => m.Groups[1].Value.Replace("\"\"", "\"")).ToArray()).ToList();

    [Fact]
    public async Task CSV_obsahuje_vsechny_zaznamy_podle_filtru_ve_formatu_pro_cesky_Excel()
    {
        var user = await SeedAsync(73);                 // víc než jedna stránka (50)
        var other = await SeedAsync(3);
        var (_, admin) = await app.AdminAsync();

        var res = await admin.GetAsync($"/Admin/Audit?handler=Csv&uzivatel={user}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/csv", res.Content.Headers.ContentType!.MediaType);
        Assert.Equal("utf-8", res.Content.Headers.ContentType.CharSet);
        var name = res.Content.Headers.ContentDisposition!.FileNameStar ?? res.Content.Headers.ContentDisposition.FileName!.Trim('"');
        Assert.Matches(@"^audit_\d{8}-\d{4}\.csv$", name);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition.DispositionType);

        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);   // UTF-8 BOM
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.DoesNotContain('﻿', text);                       // BOM jen jednou
        var rows = ParseCsv(text);
        Assert.Equal(["Datum a čas", "Uživatel", "Operace", "Kód operace", "Objekt", "ID případu", "Druh přestupku", "Podrobnosti", "IP adresa", "Výsledek"], rows[0]);
        Assert.StartsWith("\"Datum a čas\";\"Uživatel\";", text);   // středník
        Assert.Equal(73, rows.Count - 1);
        Assert.All(rows.Skip(1), r =>
        {
            Assert.Equal(10, r.Length);
            Assert.Equal(user, r[1]);
            Assert.Matches(@"^\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}:\d{2}$", r[0]);
            Assert.Equal("Zobrazení případu", r[2]);
            Assert.Equal("Úspěch", r[9]);
            Assert.Equal("10.0.0.9", r[8]);                           // IPv4 bez předpony ::ffff: jako na stránce
        });
        Assert.DoesNotContain(other, text);
        Assert.Equal("PRE-SYNT-000000", rows[1][4]);                 // nejnovější první

        // Export je v auditu: kdo, filtry, počet řádků.
        var ev = await app.Db(db => db.AuditEvents.Where(e => e.Action == AuditService.Actions.AuditExported).OrderByDescending(e => e.Id).FirstAsync());
        Assert.Contains($"uživatel obsahuje „{user}“", ev.Detail);
        Assert.Contains("řádků: 73", ev.Detail);
        Assert.NotNull(ev.UserId);
    }

    [Fact]
    public async Task CSV_respektuje_operaci_datum_a_jen_neuspechy()
    {
        var user = await SeedAsync(6, (i, e) =>
        {
            e.Success = i % 2 == 0;
            e.Action = i < 4 ? AuditService.Actions.CaseViewed : AuditService.Actions.ProtocolDownloaded;
            if (i == 5) e.At = DateTimeOffset.UtcNow.AddDays(-10);
            return e;
        });
        var (_, admin) = await app.AdminAsync();
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var rows = ParseCsv(await admin.GetStringAsync($"/Admin/Audit?handler=Csv&uzivatel={user}&akce={AuditService.Actions.CaseViewed}&neuspechy=true&od={DateTime.Now.AddDays(-2):yyyy-MM-dd}&do={today}"));
        Assert.Equal(2, rows.Count - 1);                              // i = 1, 3
        Assert.All(rows.Skip(1), r => Assert.Equal("Neúspěch", r[9]));
        Assert.All(rows.Skip(1), r => Assert.Equal(AuditService.Actions.CaseViewed, r[3]));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://zle.example.invalid\";\"klik\")", "'=HYPERLINK(\"http://zle.example.invalid\";\"klik\")")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1:A2)", "'@SUM(A1:A2)")]
    [InlineData("\t=1", "'\t=1")]
    [InlineData("PRE-2026-000001", "PRE-2026-000001")]
    [InlineData("text; se středníkem \"a uvozovkami\"", "text; se středníkem \"a uvozovkami\"")]
    public async Task CSV_injection_se_neutralizuje(string value, string expected)
    {
        var user = await SeedAsync(1, (_, e) => { e.Target = value; e.Detail = value; return e; });
        var (_, admin) = await app.AdminAsync();
        var text = await admin.GetStringAsync($"/Admin/Audit?handler=Csv&uzivatel={user}");
        var row = ParseCsv(text)[1];
        Assert.Equal(expected, row[4]);
        Assert.Equal(expected, row[7]);
        Assert.Equal("\"" + expected.Replace("\"", "\"\"") + "\"", AuditCsv.Cell(value));
    }

    [Fact]
    public async Task Uzivatelske_jmeno_zacinajici_vzorcem_se_take_neutralizuje()
    {
        Assert.Equal("\"'=cmd|' /C calc'!A0\"", AuditCsv.Cell("=cmd|' /C calc'!A0"));
        Assert.Equal("\"\"", AuditCsv.Cell(null));
        Assert.Equal("\"a\";\"'-b\"\r\n", AuditCsv.Line(["a", "-b"]));
    }

    [Fact]
    public async Task Tiskova_verze_obsahuje_vse_podle_filtru_hlavicku_a_je_v_auditu()
    {
        var user = await SeedAsync(61);
        var (adminUser, admin) = await app.AdminAsync();
        var page = await admin.GetStringAsync($"/Admin/Audit?uzivatel={user}");
        var printHref = WebUtility.HtmlDecode(Regex.Match(page, "href=\"(/Admin/AuditPrint[^\"]*)\"").Groups[1].Value);
        var csvHref = WebUtility.HtmlDecode(Regex.Match(page, "href=\"(/Admin/Audit\\?[^\"]*handler=Csv[^\"]*)\"").Groups[1].Value);
        Assert.Contains($"uzivatel={user}", printHref);              // tlačítka nesou aktuální filtry
        Assert.Contains($"uzivatel={user}", csvHref);

        var html = await admin.GetStringAsync(printHref);
        Assert.Equal(61, Regex.Matches(html, "PRE-SYNT-\\d{6}").Count);
        Assert.Contains($"uživatel obsahuje „{user}“", WebUtility.HtmlDecode(html));
        Assert.Contains(adminUser.FullName, WebUtility.HtmlDecode(Regex.Match(html, "id=\"tisk-kdo\">(.*?)</dd>").Groups[1].Value));
        Assert.DoesNotContain("class=\"sidebar\"", html);           // bez menu a lišty aplikace
        Assert.DoesNotContain("class=\"topbar\"", html);
        var cssHref = Regex.Match(html, "href=\"(/css/print(?:\\.[a-z0-9]+)?\\.css)[^\"]*\"").Groups[1].Value;
        Assert.NotEmpty(cssHref);                                     // otisk obsahu v názvu (MapStaticAssets)
        Assert.Matches("src=\"/js/print(\\.[a-z0-9]+)?\\.js", html);
        Assert.DoesNotContain("<script>", html);                    // CSP: žádný inline skript
        Assert.DoesNotContain("id=\"tisk-limit\"", html);

        var ev = await app.Db(db => db.AuditEvents.Where(e => e.Action == AuditService.Actions.AuditPrinted && e.UserId == adminUser.Id).SingleAsync());
        Assert.Contains("řádků: 61", ev.Detail);
        Assert.Contains(user, ev.Detail);

        var css = await app.CreateBrowser().GetStringAsync(cssHref);
        Assert.Contains("size:A4 landscape", css);
        Assert.Contains("counter(page)", css);
    }

    [Theory]
    [InlineData(Roles.Pcr)]
    [InlineData(Roles.Mmch)]
    public async Task Export_a_tisk_jen_pro_admina(string role)
    {
        var client = await app.LoggedInAsync(await app.CreateUserAsync($"aexp.{Guid.NewGuid():N}"[..16], role));
        var before = await app.Db(db => db.AuditEvents.CountAsync(e => e.Action == AuditService.Actions.AuditExported || e.Action == AuditService.Actions.AuditPrinted));
        foreach (var url in new[] { "/Admin/Audit?handler=Csv", "/Admin/AuditPrint" })
        {
            var res = await client.GetAsync(url);
            Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                || (res.StatusCode == HttpStatusCode.Redirect && res.Headers.Location!.OriginalString.Contains("/Account/AccessDenied")), $"{url}: {res.StatusCode}");
            Assert.NotEqual("text/csv", res.Content.Headers.ContentType?.MediaType);
        }
        var anon = app.CreateBrowser();
        foreach (var url in new[] { "/Admin/Audit?handler=Csv", "/Admin/AuditPrint" })
        {
            var res = await anon.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Contains("/Account/Login", res.Headers.Location!.OriginalString);
        }
        Assert.Equal(before, await app.Db(db => db.AuditEvents.CountAsync(e => e.Action == AuditService.Actions.AuditExported || e.Action == AuditService.Actions.AuditPrinted)));
    }
}

public class AuditExportLimitTests(AuditExportLimitAppFactory app) : IClassFixture<AuditExportLimitAppFactory>
{
    [Fact]
    public async Task Prekroceni_limitu_zkrati_vystup_a_upozorni()
    {
        var user = $"synt.limit.{Guid.NewGuid():N}"[..22];
        await app.Db(db =>
        {
            for (var i = 7; i >= 0; i--)
                db.AuditEvents.Add(new AuditEvent { At = DateTimeOffset.UtcNow.AddMinutes(-i), UserName = user, Action = AuditService.Actions.CaseViewed, Target = $"PRE-LIM-{i}" });
            return db.SaveChangesAsync();
        });
        var (_, admin) = await app.AdminAsync();

        var page = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Admin/Audit?uzivatel={user}"));
        Assert.Contains("id=\"audit-limit\"", page);
        Assert.Contains("jen nejnovějších 5", page);

        var res = await admin.GetAsync($"/Admin/Audit?handler=Csv&uzivatel={user}");
        Assert.Equal("5/8", res.Headers.GetValues("X-Export-Truncated").Single());
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal(6, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("PRE-LIM-0", text);
        Assert.DoesNotContain("PRE-LIM-7", text);

        var print = WebUtility.HtmlDecode(await admin.GetStringAsync($"/Admin/AuditPrint?uzivatel={user}"));
        Assert.Contains("id=\"tisk-limit\"", print);
        Assert.Equal(5, Regex.Matches(print, "PRE-LIM-\\d").Count);

        var ev = await app.Db(db => db.AuditEvents.Where(e => e.Action == AuditService.Actions.AuditExported).OrderByDescending(e => e.Id).FirstAsync());
        Assert.Contains("řádků: 5 z 8 (zkráceno na limit 5)", ev.Detail);
    }
}
