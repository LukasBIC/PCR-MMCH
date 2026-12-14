using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>N4: absolutní limit relace 10 h bez ohledu na aktivitu (nečinnost 30 min se posouvá).</summary>
public class SessionLifetimeTests(ClockAppFactory app) : IClassFixture<ClockAppFactory>
{
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(20); // < 30 min nečinnosti, > 1 min kontroly stampu

    /// <summary>Aktivní uživatel: každých 20 minut požadavek. Vrací stav po <paramref name="steps"/> krocích.</summary>
    private async Task<HttpResponseMessage> KeepActiveAsync(HttpClient client, int steps)
    {
        HttpResponseMessage last = null!;
        for (var i = 0; i < steps; i++)
        {
            app.Clock.Advance(Step);
            last = await client.GetAsync("/");
            if (last.StatusCode != HttpStatusCode.OK) return last;
        }
        return last;
    }

    [Fact]
    public async Task Aktivni_relace_vyprsi_po_10_hodinach()
    {
        var user = await app.CreateUserAsync("session.aktivni", Roles.Pcr);
        var client = await app.LoggedInAsync(user);

        var at940 = await KeepActiveAsync(client, 29); // 9 h 40 min
        Assert.Equal(HttpStatusCode.OK, at940.StatusCode);

        var at1000 = await KeepActiveAsync(client, 1); // 10 h 00 min
        Assert.Equal(HttpStatusCode.Redirect, at1000.StatusCode);
        Assert.StartsWith("/Account/Login", at1000.Headers.Location!.PathAndQuery);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode); // cookie je pryč

        var ev = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking()
            .SingleAsync(a => a.Action == AuditService.Actions.SessionExpired && a.UserId == user.Id));
        Assert.Equal("absolutní limit 10 h", ev.Detail);

        // Nové přihlášení heslem začíná nový interval.
        var again = await app.LoggedInAsync(user);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Zmena_hesla_limit_neprodlouzi()
    {
        var user = await app.CreateUserAsync("session.heslo", Roles.Mmch);
        var client = await app.LoggedInAsync(user);
        Assert.Equal(HttpStatusCode.OK, (await KeepActiveAsync(client, 15)).StatusCode); // 5 h

        var res = await client.PostFormAsync("/Account/ChangePassword", new()
        {
            ["Input.CurrentPassword"] = AppFactory.TestPassword,
            ["Input.NewPassword"] = "Nove-Synteticke-Heslo-2026",
            ["Input.ConfirmPassword"] = "Nove-Synteticke-Heslo-2026",
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await KeepActiveAsync(client, 14)).StatusCode); // 9 h 40 min
        Assert.Equal(HttpStatusCode.Redirect, (await KeepActiveAsync(client, 1)).StatusCode); // 10 h
    }

    [Fact]
    public async Task Necinnost_30_minut_odhlasi_driv()
    {
        var user = await app.CreateUserAsync("session.necinny", Roles.Pcr);
        var client = await app.LoggedInAsync(user);
        app.Clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }
}
