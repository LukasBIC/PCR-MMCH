using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

/// <summary>
/// Změna roku skartace pracovníkem MMCH: v interní evidenci, s důvodem, s ochranou proti souběžné úpravě a auditem.
/// Údaj PČR (cases.shred_year) i snímek předání zůstávají; skartace počítá s platným rokem.
/// </summary>
public class ShredYearTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static readonly int Year = DateTime.UtcNow.Year;

    private static long Version(string html) =>
        long.Parse(Regex.Match(html, "name=\"InfoVersion\" value=\"(\\d+)\"").Groups[1].Value);

    private async Task<(HttpClient Mmch, AppUser User)> MmchAsync()
    {
        var u = await app.CreateUserAsync($"mmch.rok.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        return (await app.LoggedInAsync(u), u);
    }

    private static async Task<HttpResponseMessage> ChangeAsync(HttpClient client, Guid caseId, string year, string reason, long? version = null)
    {
        var url = $"/Mmch/Cases/{caseId}";
        var v = version ?? Version(await client.GetStringAsync(url));
        return await client.PostFormAsync($"{url}?handler=ShredYear", new()
        {
            ["NewShredYear"] = year, ["ShredYearReason"] = reason, ["InfoVersion"] = v.ToString(),
        }, tokenFrom: url);
    }

    private Task<int?> OverrideAsync(Guid id) =>
        app.Db(db => db.MmchCaseInfos.Where(i => i.CaseId == id).Select(i => i.ShredYearOverride).FirstOrDefaultAsync());

    [Fact]
    public async Task Mmch_zmeni_rok_s_duvodem_PCR_udaj_a_snimek_zustavaji()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredYear: Year + 5);
        var (mmch, user) = await MmchAsync();
        var reason = "Prodloužení kvůli probíhajícímu řízení (syntetické)";

        var res = await ChangeAsync(mmch, c.Id, (Year + 12).ToString(), reason);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        var stored = (await app.GetCaseAsync(c.Id))!;
        Assert.Equal(Year + 5, stored.ShredYear);                       // údaj PČR beze změny
        Assert.Equal(Year + 12, await OverrideAsync(c.Id));
        var snapshot = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.SnapshotJson).SingleAsync());
        Assert.Contains((Year + 5).ToString(), snapshot);
        Assert.DoesNotContain((Year + 12).ToString(), snapshot);

        var change = await app.Db(db => db.ShredYearChanges.SingleAsync(x => x.CaseId == c.Id));
        Assert.Equal((Year + 5, Year + 12, reason, user.Id), (change.OldYear, change.NewYear, change.Reason, change.ChangedById));
        var ev = await app.Db(db => db.AuditEvents.SingleAsync(e => e.Action == AuditService.Actions.ShredYearChanged && e.CaseId == c.Id));
        Assert.Equal(user.Id, ev.UserId);
        Assert.Equal($"rok skartace {Year + 5} → {Year + 12}; důvod: {reason}", ev.Detail);

        // Detail a historie: změna je vidět včetně toho, kdo ji provedl.
        var detail = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}");
        Assert.Contains($"{Year + 12} (upraveno MMCH, původně {Year + 5} od PČR)", detail);
        Assert.Contains(user.FullName, detail);
        var history = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=historie");
        Assert.Contains($"Rok skartace změněn z {Year + 5} na {Year + 12}", history);
        Assert.Contains(reason, history);
        Assert.Contains(user.FullName, history);

        // Seznam MMCH ukazuje platný rok a hledání podle roku najde upravený rok.
        var list = await mmch.GetStringAsync($"/Mmch/Cases?q={Year + 12}");
        Assert.Contains(stored.CaseNumber, list);
        Assert.Contains("upraveno MMCH", list);

        // Opakované odeslání stejného roku nic nepřidá.
        await ChangeAsync(mmch, c.Id, (Year + 12).ToString(), "znovu");
        Assert.Equal(1, await app.Db(db => db.ShredYearChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task PCR_zmenu_nevidi()
    {
        var (_, pcr, draft) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(draft.Id)).StatusCode);
        var pcrYear = (await app.GetCaseAsync(draft.Id))!.ShredYear;
        var (mmch, _) = await MmchAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(mmch, draft.Id, (Year + 33).ToString(), "Tajný důvod MMCH")).StatusCode);

        var html = await pcr.GetStringAsync($"/Pcr/Cases/{draft.Id}");
        Assert.Contains(pcrYear.ToString(), html);
        Assert.DoesNotContain((Year + 33).ToString(), html);
        Assert.DoesNotContain("Tajný důvod MMCH", html);
        Assert.DoesNotContain("upraveno", html);
        Assert.DoesNotContain((Year + 33).ToString(), await pcr.GetStringAsync("/Pcr/Cases"));
        Assert.DoesNotContain((Year + 33).ToString(), await pcr.GetStringAsync("/"));
    }

    [Theory]
    [InlineData("-1", "důvod", "nesmí být v minulosti")]
    [InlineData("+51", "důvod", "nejpozději")]
    [InlineData("+3", "   ", "Uveďte důvod")]
    [InlineData("abc", "důvod", "celé číslo")]
    [InlineData("2030.5", "důvod", "celé číslo")]
    [InlineData("", "důvod", "Zadejte nový rok")]
    public async Task Neplatny_rok_nebo_chybejici_duvod_se_odmitne(string year, string reason, string message)
    {
        var c = await app.SubmittedCaseAsync(received: true, shredYear: Year + 5);
        var (mmch, _) = await MmchAsync();
        var value = year.StartsWith('+') || year.StartsWith('-') ? (Year + int.Parse(year)).ToString() : year;
        var res = await ChangeAsync(mmch, c.Id, value, reason);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(message, await res.Content.ReadAsStringAsync());
        Assert.Null(await OverrideAsync(c.Id));
        Assert.Equal(0, await app.Db(db => db.ShredYearChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task Horni_mez_50_let_je_jeste_povolena()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredYear: Year + 5);
        var (mmch, _) = await MmchAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(mmch, c.Id, (Year + 50).ToString(), "hranice")).StatusCode);
        Assert.Equal(Year + 50, await OverrideAsync(c.Id));
    }

    [Fact]
    public async Task Soubezna_uprava_se_nepreplacne()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredYear: Year + 5);
        var (first, _) = await MmchAsync();
        var (second, _) = await MmchAsync();
        var url = $"/Mmch/Cases/{c.Id}";
        var staleVersion = Version(await second.GetStringAsync(url));

        // První pracovník mezitím uloží eSPIS (stejná verze interní evidence).
        Assert.Equal(HttpStatusCode.Redirect, (await first.PostFormAsync($"{url}?handler=Info", new()
        {
            ["EspisNumber"] = "SYNT-ESPIS-1", ["Note"] = "", ["InfoVersion"] = Version(await first.GetStringAsync(url)).ToString(),
        }, tokenFrom: url)).StatusCode);

        var res = await ChangeAsync(second, c.Id, (Year + 9).ToString(), "souběh", staleVersion);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("mezitím změnil jiný pracovník", await res.Content.ReadAsStringAsync());
        Assert.Null(await OverrideAsync(c.Id));

        // A obráceně: po změně roku je zastaralý formulář eSPIS také konflikt.
        var espisVersion = Version(await first.GetStringAsync(url));
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(second, c.Id, (Year + 9).ToString(), "souběh 2")).StatusCode);
        var info = await first.PostFormAsync($"{url}?handler=Info", new()
        {
            ["EspisNumber"] = "SYNT-ESPIS-2", ["Note"] = "", ["InfoVersion"] = espisVersion.ToString(),
        }, tokenFrom: url);
        Assert.Contains("mezitím změnil jiný pracovník", await info.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(Roles.Pcr)]
    [InlineData(Roles.Admin)]
    public async Task PCR_ani_admin_rok_zmenit_nesmi(string role)
    {
        var c = await app.SubmittedCaseAsync(received: true, shredYear: Year + 5);
        var user = await app.CreateUserAsync($"rok.{role}.{Guid.NewGuid():N}"[..20], role);
        var other = await app.LoggedInAsync(user);
        var res = await other.PostFormAsync($"/Mmch/Cases/{c.Id}?handler=ShredYear", new()
        {
            ["NewShredYear"] = (Year + 20).ToString(), ["ShredYearReason"] = "pokus", ["InfoVersion"] = "0",
        }, tokenFrom: "/");
        // Oblast /Mmch je jen pro roli Mmch: odepřeno (přesměrování na stránku odepřeného přístupu nebo 403/404).
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
            || (res.StatusCode == HttpStatusCode.Redirect && res.Headers.Location!.OriginalString.Contains("/Account/AccessDenied")),
            $"{res.StatusCode} {res.Headers.Location}");
        Assert.Null(await OverrideAsync(c.Id));

        // Obrana v hloubce: i přímé volání služby ověří přístup MMCH.
        var (r, _) = await app.WithScopeAsync(async sp =>
        {
            var principal = await sp.GetRequiredService<Microsoft.AspNetCore.Identity.IUserClaimsPrincipalFactory<AppUser>>().CreateAsync(user);
            return await sp.GetRequiredService<MmchCaseService>().ChangeShredYearAsync(principal, c.Id, Year + 20, "pokus", 0);
        });
        Assert.Equal(MmchResult.NotFound, r);
        Assert.Null(await OverrideAsync(c.Id));
        Assert.Equal(0, await app.Db(db => db.ShredYearChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task Skartace_pocita_s_upravenym_rokem_a_vymaz_zustava_vypnuty()
    {
        // Převzatý případ s rokem skartace v minulosti = kandidát výmazu.
        var c = await app.SubmittedCaseAsync(received: true, shredYear: Year - 2);
        async Task<bool> IsCandidate() => await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().Candidates().AnyAsync(x => x.Id == c.Id));
        Assert.True(await IsCandidate());

        var (mmch, _) = await MmchAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(mmch, c.Id, (Year + 3).ToString(), "Prodloužení (syntetické)")).StatusCode);
        Assert.False(await IsCandidate());

        // Skartační přehled admina: platný rok, poznámka o úpravě, případ není mezi kandidáty.
        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.Number).SingleAsync());
        var (_, admin) = await app.AdminAsync();
        var all = await admin.GetStringAsync("/Admin/Retention");
        Assert.Contains($"upraveno MMCH · původně {Year - 2}", all);
        Assert.DoesNotContain(number, await admin.GetStringAsync("/Admin/Retention?stav=kandidati"));

        // Přehled MMCH: „Rok skartace dosažen“ už případ nepočítá (kontrola přes výpis dry-run).
        var o = new StringWriter();
        await CliCommands.RunAsync(app.Services, ["retention-report"], o, new StringWriter());
        Assert.DoesNotContain(number, o.ToString());

        // Výmaz zůstává vypnutý.
        var purge = await admin.PostFormAsync($"/Admin/Retention?handler=Purge&id={c.Id}", new() { ["Confirm"] = "true" }, tokenFrom: "/Admin/Retention");
        Assert.Equal(HttpStatusCode.Redirect, purge.StatusCode);
        Assert.Null((await app.GetCaseAsync(c.Id))!.PurgedAt);
    }
}
