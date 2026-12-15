using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>Seznamy událostí a historie: nejvýš 10 položek a „Zobrazit vše“ na úplný seznam s filtrem.</summary>
public class ListPreviewTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static string Between(string html, string start, string end)
    {
        var i = html.IndexOf(start, StringComparison.Ordinal);
        Assert.True(i >= 0, $"Nenalezeno: {start}");
        var j = html.IndexOf(end, i, StringComparison.Ordinal);
        return html[i..(j < 0 ? html.Length : j)];
    }

    private static int Count(string html, string what) => Regex.Matches(html, Regex.Escape(what)).Count;

    private Task SeedAsync(Action<AppDbContext> add) => app.WithScopeAsync(async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        add(db);
        await db.SaveChangesAsync();
        return 0;
    });

    private static AuditEvent Event(string user, string action, string? target = null, int minutesAgo = 0, Guid? userId = null) => new()
    {
        At = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), UserName = user, UserId = userId, Action = action, Target = target, Success = true,
    };

    [Fact]
    public async Task Prehled_administrace_audit_a_zmeny_uctu_nejvys_10_a_zobrazit_vse()
    {
        var admin = await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin);
        await SeedAsync(db =>
        {
            for (var i = 0; i < 14; i++)
            {
                db.AuditEvents.Add(Event("synt.spravce", AuditService.Actions.UserCreated, $"synt.ucet{i}", i));
                db.AuditEvents.Add(Event("synt.uzivatel", AuditService.Actions.LoginSuccess, "synt.uzivatel", i));
            }
        });
        var b = await app.LoggedInAsync(admin);
        var html = await b.GetStringAsync("/");

        var audit = Between(html, "Poslední auditní události", "</table>");
        Assert.Equal(ListPreview.Count, Count(audit, "<tr><td>"));
        Assert.Contains("id=\"vse-audit\" href=\"/Admin/Audit\"", audit);
        Assert.Contains(ListPreview.ShowAllText, audit);

        var security = Between(html, "id=\"zmeny-uctu\"", "</table>");
        Assert.Equal(ListPreview.Count, Count(security, "<tr><td>"));
        Assert.Contains("href=\"/Admin/Audit?skupina=bezpecnost\"", security);

        // Úplný seznam s filtrem: jen bezpečnostní změny (14 syntetických + založení účtu admina se nepočítá – jde mimo web).
        var full = await b.GetStringAsync("/Admin/Audit?skupina=bezpecnost");
        Assert.Contains("selected=\"selected\">Bezpečnostní změny účtů", full);
        Assert.DoesNotContain("<strong>" + AuditDisplay.Label(AuditService.Actions.LoginSuccess) + "</strong>", full);
        Assert.Equal(14, Count(full, "<strong>" + AuditDisplay.Label(AuditService.Actions.UserCreated) + "</strong>"));
    }

    [Fact]
    public async Task Detail_uzivatele_poslednich_10_udalosti_a_uplny_seznam_pro_ucet()
    {
        var admin = await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin);
        var user = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        await SeedAsync(db =>
        {
            for (var i = 0; i < 12; i++) db.AuditEvents.Add(Event(user.UserName!, AuditService.Actions.CaseViewed, "PRE-2026-0000" + i, i, user.Id));
            db.AuditEvents.Add(Event(admin.UserName!, AuditService.Actions.PasswordReset, user.UserName, 30));   // správa účtu
            db.AuditEvents.Add(Event(admin.UserName!, AuditService.Actions.LoginSuccess, admin.UserName, 31));  // nesouvisí
        });
        var b = await app.LoggedInAsync(admin);
        var html = await b.GetStringAsync($"/Admin/Users/{user.Id}");
        var events = Between(html, "<h3>Poslední události</h3>", "</div>\n    </div>\n</div>");
        Assert.Equal(ListPreview.Count, Count(events, "class=\"audit-item\""));
        Assert.Contains($"id=\"vse-udalosti\" href=\"/Admin/Audit?ucet={user.UserName}\"", events);

        var full = await b.GetStringAsync($"/Admin/Audit?ucet={user.UserName}");
        Assert.Contains("id=\"filtr-ucet\"", full);
        Assert.Contains("13 událostí podle filtru", full);       // 12 zobrazení uživatelem + reset hesla jeho účtu (přihlášení admina ne)
    }

    [Fact]
    public async Task Historie_pripadu_MMCH_nejvys_10_a_uplny_seznam_s_filtrem_typu()
    {
        var pcr = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var mmch = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        var c = await app.SeedCaseAsync(pcr, OffenseKind.Traffic, CaseStatus.Submitted, AttachmentStatus.Complete);
        await SeedAsync(db =>
        {
            for (var i = 0; i < 12; i++)
                db.ShredYearChanges.Add(new ShredYearChange { CaseId = c.Id, OldYear = 2030 + i, NewYear = 2031 + i, Reason = "Syntetický důvod",
                    ChangedAt = DateTimeOffset.UtcNow.AddMinutes(-i), ChangedById = mmch.Id });
        });
        var b = await app.LoggedInAsync(mmch);

        var html = await b.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=historie");
        var timeline = Between(html, "id=\"historie\"", "class=\"list-more\"");
        Assert.Equal(ListPreview.Count, Count(timeline, "class=\"audit-item\""));
        Assert.Contains($"href=\"/Mmch/Cases/{c.Id}?tab=historie&amp;historie=vse\"", html);
        Assert.Contains("10 z 15", html);                         // 12 změn + čeká na převzetí + předání + založení

        var full = await b.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=historie&historie=vse");
        Assert.Contains("id=\"historie-filtr\"", full);
        Assert.Equal(15, Count(Between(full, "id=\"historie\"", "class=\"list-more\""), "class=\"audit-item\""));

        var only = await b.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=historie&historie=vse&typ=skartace");
        var items = Between(only, "id=\"historie\"", "class=\"list-more\"");
        Assert.Equal(12, Count(items, "class=\"audit-item\""));
        Assert.DoesNotContain("Založení případu", items);
    }

    [Fact]
    public async Task Fronta_aviz_poslednich_10_a_uplny_seznam_se_strankovanim_a_filtrem()
    {
        var admin = await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin);
        await SeedAsync(db =>
        {
            for (var i = 0; i < 12; i++)
                db.OutboxEmails.Add(new OutboxEmail { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-i), To = "mmch@example.invalid",
                    Subject = $"Syntetické avízo {i:00}", Body = "x", Status = OutboxStatus.Sent, SentAt = DateTimeOffset.UtcNow, NextAttemptAt = DateTimeOffset.UtcNow });
            db.OutboxEmails.Add(new OutboxEmail { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow.AddHours(-2), To = "mmch@example.invalid",
                Subject = "Syntetické avízo selhalo", Body = "x", Status = OutboxStatus.Failed, Attempts = 5, NextAttemptAt = DateTimeOffset.UtcNow });
        });
        var b = await app.LoggedInAsync(admin);

        var html = await b.GetStringAsync("/Admin/Outbox");
        Assert.Equal(ListPreview.Count, Count(html, "<strong>Syntetické avízo"));
        Assert.Contains("id=\"vse-avize\" href=\"/Admin/Outbox?vse=true\"", html);

        var full = await b.GetStringAsync("/Admin/Outbox?vse=true");
        Assert.Equal(13, Count(full, "<strong>Syntetické avízo"));
        var failed = await b.GetStringAsync("/Admin/Outbox?stav=selhalo&vse=true");
        Assert.Equal(1, Count(failed, "<strong>Syntetické avízo"));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/Admin/Outbox?vse=true&strana=99")).StatusCode);
    }

    [Fact]
    public async Task Prehledy_PCR_a_MMCH_nejvys_10_pripadu_a_zobrazit_vse()
    {
        var pcr = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var mmch = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        for (var i = 0; i < 12; i++) await app.SeedCaseAsync(pcr, OffenseKind.Traffic, CaseStatus.Submitted, AttachmentStatus.Complete);

        foreach (var (user, all) in new[] { (pcr, Navigation.PcrCases), (mmch, Navigation.MmchCases) })
        {
            var html = await (await app.LoggedInAsync(user)).GetStringAsync("/");
            Assert.Contains($"id=\"vse-pripady\" href=\"{all}\"", html);
            Assert.InRange(Count(Between(html, "id=\"vse-pripady\"", "</table>"), "<tr"), 1, ListPreview.Count + 1);  // + záhlaví
        }
    }
}
