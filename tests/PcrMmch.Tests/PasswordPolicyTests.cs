using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Security;

namespace PcrMmch.Tests;

/// <summary>Pravidla hesel podle ZoKB (vyhl. 82/2018 Sb.) – čistá logika.</summary>
public class PasswordPolicyRulesTests
{
    [Theory]
    [InlineData("Kratke-1a", "ZokbLength")]                       // 9 znaků
    [InlineData("jenmalapismenaadlouha", "ZokbGroups")]           // 1 skupina
    [InlineData("malaavelkaPISMENA", "ZokbGroups")]               // 2 skupiny
    [InlineData("Ukazkovy-Novak-77", "ZokbContainsName")]          // příjmení
    [InlineData("ukazkove-JNOVAK-heslo", "ZokbContainsName")]       // login bez ohledu na velikost
    [InlineData("Heslo-Stastna-99", "ZokbContainsName")]          // jméno bez diakritiky („Šťastná“)
    public void Neplatne_heslo_vrati_ceskou_chybu(string password, string code)
    {
        var errors = PasswordPolicy.Check(password, "jnovak", "Jana Šťastná Novák");
        Assert.Contains(errors, e => e.Code == code);
        Assert.All(errors, e => Assert.Matches("[ěščřžýáíéůú]|Heslo", e.Description));
    }

    [Fact]
    public void Tri_ze_ctyr_skupin()
    {
        Assert.Equal(3, PasswordPolicy.GroupCount("tri-skupiny-mala-cislice-12"));   // malá + speciální + číslice
        Assert.Equal(2, PasswordPolicy.GroupCount("VELKA-A-SPECIALNI-ZNAKY"));       // velká + speciální
        Assert.Equal(4, PasswordPolicy.GroupCount("Čtyři-Skupiny-2026"));
        Assert.Empty(PasswordPolicy.Check("tri-skupiny-mala-cislice-12", "x", "Y"));
        Assert.Contains(PasswordPolicy.Check("VELKA-A-SPECIALNI-ZNAKY", "x", "Y"), e => e.Code == "ZokbGroups");
    }

    [Fact]
    public void Kratke_casti_jmena_se_nekontroluji_a_platne_heslo_projde()
    {
        Assert.Empty(PasswordPolicy.Check("Al-ve-Meste-2026", "al", "Al Bo"));
        Assert.Equal(4, PasswordPolicy.Rules.Length);
        Assert.Contains("12", PasswordPolicy.Rules[0]);
    }

    [Fact]
    public void Generovane_docasne_heslo_splnuje_pravidla()
    {
        for (var i = 0; i < 200; i++)
            Assert.Empty(PasswordPolicy.Check(CliCommands.GeneratePasswordFor("ana", "Ana Eva Ola"), "ana", "Ana Eva Ola"));
    }
}

public class PasswordChangeTests(ClockAppFactory app) : IClassFixture<ClockAppFactory>
{
    private static Dictionary<string, string> Form(string current, string next, string? confirm = null) => new()
    {
        ["Input.CurrentPassword"] = current, ["Input.NewPassword"] = next, ["Input.ConfirmPassword"] = confirm ?? next,
    };

    [Theory]
    [InlineData(Roles.Pcr)]
    [InlineData(Roles.Mmch)]
    [InlineData(Roles.Admin)]
    public async Task Odkaz_Zmenit_heslo_je_v_menu_pro_vsechny_role_a_formular_ukazuje_pravidla(string role)
    {
        var user = await app.CreateUserAsync($"menu.{role.ToLowerInvariant()}.{Guid.NewGuid():N}"[..20], role);
        var client = await app.LoggedInAsync(user);
        Assert.Contains("href=\"/Account/ChangePassword\" id=\"zmenit-heslo\"", await client.GetStringAsync("/"));
        var page = await client.GetStringAsync("/Account/ChangePassword");
        foreach (var rule in PasswordPolicy.Rules)
            Assert.Contains(rule.Split(" (")[0], page);              // „+“ v závorce Razor kóduje jako entitu
        Assert.Contains("vyhlášky o kybernetické bezpečnosti", page);
        Assert.Matches(@"<script src=""/js/password(\.[a-z0-9]+)?\.js""", page);   // název s otiskem (MapStaticAssets)
        Assert.Contains("data-forbidden=", page);
        Assert.DoesNotContain("<script>", page);                               // CSP: žádný inline skript
    }

    [Fact]
    public async Task Zmena_hesla_odhlasi_ostatni_relace_zapise_audit_a_posle_upozorneni()
    {
        var user = await app.CreateUserAsync("zmena.relace", Roles.Mmch);
        await app.Db(db => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.Email, "zmena.relace@example.invalid")));
        var here = await app.LoggedInAsync(user);
        var other = await app.LoggedInAsync(user);

        var res = await here.PostFormAsync("/Account/ChangePassword", Form(AppFactory.TestPassword, "Jine-Vzorove-Tajne-77"));
        Assert.Contains("Heslo bylo změněno", await res.Content.ReadAsStringAsync());

        app.Clock.Advance(TimeSpan.FromMinutes(2));                             // kontrola security stampu (1 min)
        Assert.Equal(HttpStatusCode.OK, (await here.GetAsync("/")).StatusCode);
        var kicked = await other.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, kicked.StatusCode);
        Assert.StartsWith("/Account/Login", kicked.Headers.Location!.PathAndQuery);

        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking().SingleAsync(m => m.Kind == OutboxKind.UserNotice && m.RecipientUserId == user.Id));
        Assert.Equal("zmena.relace@example.invalid", mail.To);
        Assert.StartsWith("Vaše heslo bylo změněno", mail.Subject);
        Assert.DoesNotContain("Jine-Vzorove-Tajne-77", mail.Body);
        var audit = await app.Db(db => db.AuditEvents.AsNoTracking()
            .SingleAsync(e => e.Action == AuditService.Actions.PasswordChanged && e.Target == user.UserName));
        Assert.Contains("ostatní relace odhlášeny", audit.Detail);
        Assert.Contains("upozornění e-mailem zařazeno", audit.Detail);
        Assert.DoesNotContain("Jine-Vzorove", audit.Detail);
    }

    [Fact]
    public async Task Server_odmitne_heslo_podle_ZoKB_a_poslednich_5_hesel()
    {
        var user = await app.CreateUserAsync("zokb.kontrola", Roles.Pcr);
        var client = await app.LoggedInAsync(user);
        async Task<string> Change(string current, string next) =>
            await (await client.PostFormAsync("/Account/ChangePassword", Form(current, next))).Content.ReadAsStringAsync();

        Assert.Contains("alespoň 3 ze 4 skupin", await Change(AppFactory.TestPassword, "jenom-mala-pismena"));
        Assert.Contains("nesmí obsahovat přihlašovací jméno", await Change(AppFactory.TestPassword, "Moje-Kontrola-2026"));
        Assert.Contains("alespoň 12 znaků", await Change(AppFactory.TestPassword, "Kratke-1"));
        Assert.Contains("Hesla se neshodují", await (await client.PostFormAsync("/Account/ChangePassword",
            Form(AppFactory.TestPassword, "Vzorove-Heslo-01", "Vzorove-Heslo-02"))).Content.ReadAsStringAsync());

        // P0 = TestPassword; postupně P1..P5. Historie drží posledních 5 (P1..P5) → P1 neprojde, P0 už ano.
        var current = AppFactory.TestPassword;
        var next = Enumerable.Range(1, 5).Select(i => $"Vzorove-Tajne-{i:00}-x").ToArray();
        foreach (var p in next)
        {
            var html = await Change(current, p);
            Assert.Contains("Heslo bylo změněno", html);
            current = p;
        }
        Assert.Equal(PasswordPolicy.HistoryCount, await app.Db(db => db.PasswordHistory.CountAsync(h => h.UserId == user.Id)));
        Assert.Contains("posledních 5 hesel", await Change(current, next[0]));
        Assert.Contains("posledních 5 hesel", await Change(current, next[3]));
        Assert.Contains("Heslo bylo změněno", await Change(current, AppFactory.TestPassword));
        Assert.True(await app.Db(db => db.PasswordHistory.CountAsync(h => h.UserId == user.Id)) <= PasswordPolicy.HistoryCount);
    }

    [Fact]
    public async Task Docasne_heslo_od_admina_splnuje_pravidla_a_povinna_zmena_je_kontroluje()
    {
        var target = await app.CreateUserAsync("reset.zokb", Roles.Pcr);
        var (_, admin) = await app.AdminAsync();
        var res = await admin.PostFormAsync($"/Admin/Users/{target.Id}?handler=ResetPassword", new(), tokenFrom: $"/Admin/Users/{target.Id}");
        var temp = AdminHelpers.Secret(await res.Content.ReadAsStringAsync())!;
        Assert.Empty(PasswordPolicy.Check(temp, target.UserName, target.FullName));

        var client = await app.LoggedInAsync(target, temp);
        Assert.Contains("Je nutné změnit dočasné heslo", await client.GetStringAsync("/Account/ChangePassword"));
        Assert.Contains("alespoň 3 ze 4 skupin", await (await client.PostFormAsync("/Account/ChangePassword",
            Form(temp, "vsechno-mala-a-dlouha"))).Content.ReadAsStringAsync());
        Assert.Contains("Heslo bylo změněno", await (await client.PostFormAsync("/Account/ChangePassword",
            Form(temp, "Spravne-Nove-Tajne-5"))).Content.ReadAsStringAsync());
        // Reset uloží dočasné heslo do historie – nelze ho hned použít znovu jako trvalé.
        Assert.True(await app.Db(db => db.PasswordHistory.AnyAsync(h => h.UserId == target.Id)));
    }

    [Fact]
    public async Task Novy_uzivatel_od_admina_nesmi_mit_login_smazany()
    {
        var (_, admin) = await app.AdminAsync();
        var html = await (await admin.PostFormAsync("/Admin/Users/New", new()
        {
            ["UserName"] = "smazany-1234", ["Input.FullName"] = "Syntetický Test", ["Input.Role"] = Roles.Pcr,
        })).Content.ReadAsStringAsync();
        Assert.Contains("vyhrazeno pro smazané účty", html);
    }
}

/// <summary>Migrace 0.11.0 založí historii hesel ze současných hesel (aby nešlo hned znovu nastavit stávající heslo).</summary>
public class PasswordHistoryMigrationTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Migrace_zalozi_historii_ze_soucasnych_hesel()
    {
        var u = await app.CreateUserAsync("migrace.historie", Roles.Mmch);
        await app.Db(async db =>
        {
            var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
            await migrator.MigrateAsync(PreviousMigration);
            await migrator.MigrateAsync();
            return 0;
        });
        var hash = await app.Db(db => db.Users.Where(x => x.Id == u.Id).Select(x => x.PasswordHash).SingleAsync());
        Assert.Equal([hash], await app.Db(db => db.PasswordHistory.Where(h => h.UserId == u.Id).Select(h => h.PasswordHash).ToListAsync()));
    }

    private const string PreviousMigration = "20261216101603_PrestupceDatumSkartace";
}
