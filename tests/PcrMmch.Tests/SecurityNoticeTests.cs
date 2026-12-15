using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>
/// S1: administrátor si může založit účet MMCH nebo resetovat heslo a dostat se tak k obsahu. Každá taková změna
/// proto jde bezpečnostním avízem mimo administrátora a je vidět na jeho přehledu.
/// </summary>
public class SecurityNoticeTests(SecurityNoticeAppFactory app) : IClassFixture<SecurityNoticeAppFactory>
{
    private Task<List<OutboxEmail>> NoticesAsync(string account) =>
        app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().OutboxEmails.AsNoTracking()
            .Where(m => m.Kind == OutboxKind.Security && m.Subject.EndsWith("– " + account)).OrderBy(m => m.CreatedAt).ToListAsync());

    [Fact]
    public async Task Zalozeni_reset_hesla_a_zmena_role_posle_avizo_bez_hesla()
    {
        var (admin, client) = await app.AdminAsync();
        var res = await client.PostFormAsync("/Admin/Users/New", new()
        {
            ["UserName"] = "avizo.mmch", ["Input.FullName"] = "Syntetický referent", ["Input.Role"] = Roles.Mmch,
        });
        var created = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleAsync(u => u.UserName == "avizo.mmch"));
        var passwords = new List<string> { AdminHelpers.Secret(await res.Content.ReadAsStringAsync())! };

        // Změna jména bez změny role avízo nevyvolá, změna role ano.
        var url = $"/Admin/Users/{created.Id}";
        await client.PostFormAsync(url, new() { ["Input.FullName"] = "Jiné jméno", ["Input.Role"] = Roles.Mmch, ["IsActive"] = "true" });
        await client.PostFormAsync(url, new() { ["Input.FullName"] = "Jiné jméno", ["Input.Role"] = Roles.Pcr, ["IsActive"] = "true" });
        var reset = await client.PostFormAsync($"{url}?handler=ResetPassword", new(), tokenFrom: url);
        passwords.Add(AdminHelpers.Secret(await reset.Content.ReadAsStringAsync())!);

        var notices = await NoticesAsync("avizo.mmch");
        Assert.Equal(3, notices.Count);
        Assert.Equal(["Bezpečnostní avízo: založení účtu – avizo.mmch", "Bezpečnostní avízo: změna role – avizo.mmch", "Bezpečnostní avízo: reset hesla – avizo.mmch"],
            notices.Select(n => n.Subject));
        Assert.All(notices, n =>
        {
            Assert.Equal(OutboxStatus.Pending, n.Status);
            Assert.Equal("vedouci-mmch@example.invalid, bezpecnost@example.invalid", n.To);
            Assert.Contains("Provedl: " + admin.UserName + " (zdroj: web)", n.Body);
            Assert.All(passwords, p => Assert.DoesNotContain(p, n.Body + n.Subject));
            Assert.Null(n.CaseId);
        });
        Assert.Contains("role Mmch", notices[0].Body);
        Assert.Contains("Mmch → Pcr", notices[1].Body);

        // Audit má samostatnou událost změny role (pro přehled admina).
        var roleEv = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking()
            .SingleAsync(e => e.Action == AuditService.Actions.UserRoleChanged && e.Target == "avizo.mmch"));
        Assert.Equal("Mmch→Pcr", roleEv.Detail);

        // Přehled admina ukazuje změny účtů; upozornění na chybějící příjemce chybí, protože jsou nastaveni.
        var html = await client.GetStringAsync("/");
        Assert.Contains("Bezpečnostně významné změny účtů", html);
        Assert.Contains("Změna role uživatele", html);
        Assert.Contains("Uživatel MMCH → Uživatel PČR", html); // srozumitelně, ne „Mmch→Pcr“
        Assert.DoesNotContain("zdroj=", html);
        Assert.DoesNotContain("Nejsou nastaveni příjemci bezpečnostních avíz", html);
    }

    [Fact]
    public async Task Zalozeni_admina_z_prikazove_radky_posle_avizo()
    {
        var o = new StringWriter();
        Assert.Equal(0, await CliCommands.RunAsync(app.Services, ["create-admin", "--username", "avizo.cli"], o, new StringWriter()));
        var n = Assert.Single(await NoticesAsync("avizo.cli"));
        Assert.Contains("založení účtu administrátora", n.Subject);
        Assert.Contains("zdroj: příkazová řádka na serveru", n.Body);
        var password = o.ToString().Split(':').Last().Trim();
        Assert.DoesNotContain(password, n.Body);
    }
}

/// <summary>Bez nastavených příjemců: avízo se uloží jako nedoručitelné a přehled admina na to upozorní.</summary>
public class SecurityNoticeWithoutRecipientsTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Bez_prijemcu_je_avizo_nedorucitelne_a_admin_vidi_upozorneni()
    {
        var (_, client) = await app.AdminAsync();
        await client.PostFormAsync("/Admin/Users/New", new() { ["UserName"] = "avizo.bezadres", ["Input.FullName"] = "X", ["Input.Role"] = Roles.Pcr });
        var n = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().OutboxEmails.AsNoTracking()
            .SingleAsync(m => m.Kind == OutboxKind.Security && m.Subject.EndsWith("– avizo.bezadres")));
        Assert.Equal(OutboxStatus.Failed, n.Status);
        Assert.Contains("Nejsou nastaveni příjemci upozornění na změny účtů", n.LastError);
        var home = await client.GetStringAsync("/");
        Assert.Contains("E-mailová upozornění na změny účtů nejsou nastavena", home);
        Assert.DoesNotContain("Notifications:", home);
    }
}
