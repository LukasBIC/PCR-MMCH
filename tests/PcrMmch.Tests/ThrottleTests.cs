using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

internal static class ThrottleAudit
{
    public static Task<List<AuditEvent>> AuditAsync(this AppFactory app, string action) =>
        app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().Where(a => a.Action == action).ToListAsync());
}

/// <summary>S2: limit pokusů o přihlášení z jedné adresy.</summary>
public class LoginLimitTests(LoginLimitAppFactory app) : IClassFixture<LoginLimitAppFactory>
{
    private Task<List<AuditEvent>> AuditAsync(string action) => app.AuditAsync(action);

    [Fact]
    public async Task Limit_pokusu_o_prihlaseni_z_jedne_adresy()
    {
        var client = app.CreateBrowser();
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.LoginAsync("throttle.neexistuje", "Spatne-Heslo-123")).StatusCode);

        // Další pokusy v okně odmítne limiter ještě před ověřením hesla – i pro existující účet se správným heslem.
        var user = await app.CreateUserAsync("throttle.platny", Roles.Pcr);
        for (var i = 0; i < 3; i++)
        {
            var res = await client.LoginAsync(user.UserName!);
            Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
            Assert.True(res.Headers.Contains("Retry-After"));
            Assert.Contains("Příliš mnoho pokusů", await res.Content.ReadAsStringAsync());
        }
        // Stránka přihlášení (GET) zůstává dostupná.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Login")).StatusCode);

        // Audit: jen jedno odmítnutí za okno, žádný úspěšný login, zámek účtu se nedotkl.
        Assert.Single(await AuditAsync(AuditService.Actions.LoginRateLimited));
        Assert.DoesNotContain(await AuditAsync(AuditService.Actions.LoginSuccess), e => e.Target == user.UserName);
        var stored = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Users.AsNoTracking().FirstAsync(u => u.Id == user.Id));
        Assert.Equal(0, stored.AccessFailedCount);
    }
}

/// <summary>N7: omezení zápisů odepřených přístupů do auditu.</summary>
public class DeniedAuditLimitTests(DeniedAuditLimitAppFactory app) : IClassFixture<DeniedAuditLimitAppFactory>
{
    private Task<List<AuditEvent>> AuditAsync(string action) => app.AuditAsync(action);

    [Fact]
    public async Task Odeprene_pristupy_neplni_audit_bez_omezeni()
    {
        var mmch = await app.CreateUserAsync("throttle.mmch", Roles.Mmch);
        var id = mmch.Id;
        var client = await app.LoggedInAsync(mmch);
        for (var i = 0; i < 8; i++)
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Mmch/Cases/{Guid.NewGuid()}/Videos/{Guid.NewGuid()}")).StatusCode);

        var denied = (await AuditAsync(AuditService.Actions.AccessDenied)).Where(e => e.UserId == id).ToList();
        var throttled = (await AuditAsync(AuditService.Actions.AccessDeniedThrottled)).Where(e => e.UserId == id).ToList();
        Assert.Equal(3, denied.Count);
        var t = Assert.Single(throttled);
        Assert.False(t.Success);
        Assert.Contains("nezapisují", t.Detail);
    }
}
