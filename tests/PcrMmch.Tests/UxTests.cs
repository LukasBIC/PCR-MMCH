using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>Horní lišta (nadpis stránky, drobečková navigace, uživatel), karta fronty avíz a audit.</summary>
public class UxTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static string H1(string html) => WebUtility.HtmlDecode(Regex.Match(html, "<h1>(.*?)</h1>").Groups[1].Value);

    private static string[] Crumbs(string html) =>
        Regex.Matches(Regex.Match(html, "<nav class=\"breadcrumb\"[^>]*>(.*?)</nav>", RegexOptions.Singleline).Groups[1].Value, "<li[^>]*>(.*?)</li>", RegexOptions.Singleline)
            .Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", "").Trim())).ToArray();

    private static void AssertHeader(string html, params string[] expected)
    {
        // Domovská stránka role: jen nadpis, drobečková navigace by ho opakovala.
        Assert.Equal(expected.Length == 1 ? [] : expected, Crumbs(html));
        Assert.Equal(expected.Length > 1, html.Contains("class=\"breadcrumb\""));
        Assert.Equal(expected[^1], H1(html));                      // poslední článek = nadpis stránky
        Assert.Single(Regex.Matches(html, "<h1>"));
        Assert.DoesNotContain("Elektronické předávání videozáznamů</h1>", html);
        Assert.DoesNotContain("four-stripe", html);
    }

    [Fact]
    public async Task Admin_stranky_maji_nadpis_a_drobeckovou_navigaci_podle_stranky()
    {
        var (u, admin) = await app.AdminAsync();
        AssertHeader(await admin.GetStringAsync("/"), "Správa systému");
        AssertHeader(await admin.GetStringAsync("/Admin/Audit"), "Správa systému", "Auditní log");
        AssertHeader(await admin.GetStringAsync("/Admin/Retention"), "Správa systému", "Skartační přehled");
        AssertHeader(await admin.GetStringAsync("/Admin/Outbox"), "Správa systému", "Fronta avíz");
        AssertHeader(await admin.GetStringAsync("/Admin/Users"), "Správa systému", "Uživatelé a role");
        AssertHeader(await admin.GetStringAsync("/Admin/Users/New"), "Správa systému", "Uživatelé a role", "Nový uživatel");
        var other = await app.CreateUserAsync($"ux.{Guid.NewGuid():N}"[..14], Roles.Pcr);
        var edit = await admin.GetStringAsync($"/Admin/Users/{other.Id}");
        AssertHeader(edit, "Správa systému", "Uživatelé a role", other.FullName);
        Assert.Contains("<a href=\"/Admin/Users\">Uživatelé a role</a>", edit);
        Assert.Contains("<a href=\"/\">Správa systému</a>", edit);
    }

    [Fact]
    public async Task PCR_a_MMCH_stranky_maji_nadpis_a_drobeckovou_navigaci_podle_stranky()
    {
        var (_, pcr, draft) = await app.ReadyDraftAsync();
        AssertHeader(await pcr.GetStringAsync("/"), "Přehled případů");
        AssertHeader(await pcr.GetStringAsync("/Pcr/Cases"), "Přehled případů", "Historie předání");
        AssertHeader(await pcr.GetStringAsync("/Pcr/Cases/New"), "Přehled případů", "Nové předání");
        foreach (var step in new[] { "Edit", "Videos", "Review" })
            AssertHeader(await pcr.GetStringAsync($"/Pcr/Cases/{draft.Id}/{step}"), "Přehled případů", "Nové předání", $"Rozpracovaný případ {draft.CaseNumber}");
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(draft.Id)).StatusCode);
        AssertHeader(await pcr.GetStringAsync($"/Pcr/Cases/{draft.Id}"), "Přehled případů", "Historie předání", draft.CaseNumber);

        var mmch = await app.LoggedInAsync(await app.CreateUserAsync($"ux.m.{Guid.NewGuid():N}"[..14], Roles.Mmch));
        AssertHeader(await mmch.GetStringAsync("/"), "Přehled MMCH");
        AssertHeader(await mmch.GetStringAsync("/Mmch/Cases"), "Přehled MMCH", "Přijaté případy");
        AssertHeader(await mmch.GetStringAsync($"/Mmch/Cases/{draft.Id}"), "Přehled MMCH", "Přijaté případy", draft.CaseNumber);
    }

    [Fact]
    public async Task Uzivatel_v_liste_ukazuje_jmeno_a_roli_bez_opakovani()
    {
        var u = await app.CreateUserAsync($"ux.p.{Guid.NewGuid():N}"[..14], Roles.Pcr);
        var html = await (await app.LoggedInAsync(u)).GetStringAsync("/");
        Assert.Contains($"<b>{u.FullName}</b><small>{u.UserName} · Uživatel PČR</small>", WebUtility.HtmlDecode(html));

        // Účet pojmenovaný stejně jako role (typicky „Administrátor“ z create-admin): uživatelské jméno + role.
        var admin = await app.CreateUserAsync($"ux.a.{Guid.NewGuid():N}"[..14], Roles.Admin);
        await app.Db(async db => { var x = await db.Users.SingleAsync(z => z.Id == admin.Id); x.FullName = "Administrátor"; return await db.SaveChangesAsync(); });
        var a = WebUtility.HtmlDecode(await (await app.LoggedInAsync(admin)).GetStringAsync("/"));
        Assert.Contains($"<b>{admin.UserName}</b><small>Administrátor</small>", a);
        Assert.DoesNotContain("<b>Administrátor</b><small>Administrátor</small>", a);
    }

    [Fact]
    public async Task Karta_fronty_zvyrazni_selhana_aviza_s_proklikem()
    {
        var (_, admin) = await app.AdminAsync();
        string Card(string html) => Regex.Match(html, "<a class=\"card stat[^\"]*\" href=\"[^\"]*\" id=\"karta-fronta\">.*?</a>", RegexOptions.Singleline).Value;

        await app.Db(db => db.OutboxEmails.Where(m => m.Status == OutboxStatus.Failed).ExecuteDeleteAsync());
        var ok = Card(await admin.GetStringAsync("/"));
        Assert.Contains("href=\"/Admin/Outbox\"", ok);
        Assert.DoesNotContain("stat-alert", ok);

        await app.Db(db =>
        {
            for (var i = 0; i < 3; i++)
                db.OutboxEmails.Add(new OutboxEmail { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow, Subject = "Syntetické avízo", Body = "-", Status = OutboxStatus.Failed, NextAttemptAt = DateTimeOffset.UtcNow, LastError = "test" });
            return db.SaveChangesAsync();
        });
        var bad = Card(await admin.GetStringAsync("/"));
        Assert.Contains("stat-alert", bad);
        Assert.Contains("href=\"/Admin/Outbox?stav=selhalo\"", bad);
        Assert.Matches("<b>3</b>", bad);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Admin/Outbox?stav=selhalo")).StatusCode);
        await app.Db(db => db.OutboxEmails.Where(m => m.Status == OutboxStatus.Failed).ExecuteDeleteAsync());
    }

    [Theory]
    [InlineData(AuditService.Actions.LoginSuccess, "pepa", "pepa", null)]
    [InlineData(AuditService.Actions.Logout, "pepa", "PEPA", null)]
    [InlineData(AuditService.Actions.LoginFailed, "anonym", "admin", "admin")]   // pokus na cizí účet zůstává vidět
    [InlineData(AuditService.Actions.UserCreated, "admin", "admin", "admin")]     // jiné operace beze změny
    public void Objekt_shodny_s_uzivatelem_se_u_prihlaseni_neopakuje(string action, string user, string target, string? expected) =>
        Assert.Equal(expected, AuditDisplay.Target(action, target, user));

    [Theory]
    [InlineData("::ffff:172.30.80.1", "172.30.80.1")]
    [InlineData("10.0.19.20", "10.0.19.20")]
    [InlineData("::1", "::1")]
    [InlineData(null, null)]
    public void IP_adresa_bez_predpony_IPv6(string? ip, string? expected) => Assert.Equal(expected, AuditDisplay.Ip(ip));

    [Fact]
    public async Task Audit_prihlaseni_neopakuje_uzivatele_v_objektu()
    {
        var u = await app.CreateUserAsync($"ux.l.{Guid.NewGuid():N}"[..14], Roles.Mmch);
        await app.LoggedInAsync(u);
        var (_, admin) = await app.AdminAsync();
        var html = await admin.GetStringAsync($"/Admin/Audit?uzivatel={u.UserName}");
        var row = Regex.Matches(html, "<tr>(.*?)</tr>", RegexOptions.Singleline).Select(m => m.Value).First(r => r.Contains(AuditService.Actions.LoginSuccess));
        Assert.Single(Regex.Matches(row, Regex.Escape(u.UserName!)));
        Assert.Contains("class=\"audit-table\"", html);
    }
}
