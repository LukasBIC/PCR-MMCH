using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

public class CliTests(AppFactory app) : IClassFixture<AppFactory>
{
    private async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = await CliCommands.RunAsync(app.Services, args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task Create_admin_zalozi_admina_s_docasnym_heslem_a_auditem()
    {
        var (code, output, _) = await RunAsync("create-admin", "--username", "admin.cli", "--name", "Správce Test");
        Assert.Equal(0, code);
        var password = output.Split(':').Last().Trim();
        Assert.True(password.Length >= 20);

        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByNameAsync("admin.cli");
        Assert.NotNull(user);
        Assert.True(user.MustChangePassword);
        Assert.True(user.IsActive);
        Assert.True(await users.IsInRoleAsync(user, Roles.Admin));
        Assert.True(await users.CheckPasswordAsync(user, password));

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var audit = await db.AuditEvents.SingleAsync(a => a.Action == AuditService.Actions.AdminBootstrapped && a.Target == "admin.cli");
        Assert.DoesNotContain(password, audit.Detail ?? "");
    }

    [Fact]
    public async Task Create_admin_nezmeni_heslo_existujiciho_uzivatele()
    {
        Assert.Equal(0, (await RunAsync("create-admin", "--username", "admin.dvakrat")).Code);
        var (code, _, err) = await RunAsync("create-admin", "--username", "admin.dvakrat");
        Assert.Equal(4, code);
        Assert.Contains("již existuje", err);
    }

    [Theory]
    [InlineData("create-admin")]
    [InlineData("create-admin", "--username")]
    [InlineData("create-admin", "--username", "--name", "X")]
    [InlineData("create-user", "--username", "u1")]
    [InlineData("create-user", "--username", "u1", "--role", "Admin")]
    [InlineData("create-user", "--username", "u1", "--role", "Neexistuje")]
    public async Task Neplatne_parametry_vraci_chybu(params string[] args)
    {
        var (code, output, _) = await RunAsync(args);
        Assert.Equal(2, code);
        Assert.DoesNotContain("heslo", output);
    }

    [Theory]
    [InlineData("pcr", Roles.Pcr)]
    [InlineData("mmch", Roles.Mmch)]
    public async Task Create_user_zalozi_uzivatele_v_roli(string role, string expectedRole)
    {
        var name = $"cli.{role}";
        Assert.Equal(0, (await RunAsync("create-user", "--username", name, "--role", role)).Code);
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByNameAsync(name);
        Assert.NotNull(user);
        Assert.Equal([expectedRole], await users.GetRolesAsync(user));
        Assert.True(user.MustChangePassword);
    }

    [Fact]
    public async Task Generovana_hesla_splnuji_politiku_hesel()
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var dummy = new AppUser { UserName = "x" };
        var seen = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var p = CliCommands.GeneratePassword();
            Assert.True(seen.Add(p));
            foreach (var v in users.PasswordValidators)
                Assert.True((await v.ValidateAsync(users, dummy, p)).Succeeded, $"Heslo neprošlo politikou: délka {p.Length}");
        }
    }

    [Fact]
    public async Task Neznamy_prikaz_vraci_chybu()
    {
        var (code, _, err) = await RunAsync("drop-everything");
        Assert.Equal(1, code);
        Assert.Contains("Neznámý příkaz", err);
    }
}
