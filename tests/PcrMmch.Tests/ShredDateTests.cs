using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

/// <summary>
/// Změna data skartace pracovníkem MMCH (0.10.0): datum z kalendáře (nejdříve zítra), bez důvodu, s ochranou proti
/// souběžné úpravě, historií a auditem (kdo, kdy, staré a nové datum). Datum v protokolu a pro PČR zůstává.
/// </summary>
public class ShredDateTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static DateOnly Today => AppTime.Today(TimeProvider.System);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static long Version(string html) =>
        long.Parse(Regex.Match(html, "name=\"InfoVersion\" value=\"(\\d+)\"").Groups[1].Value);

    private async Task<(HttpClient Mmch, AppUser User)> MmchAsync()
    {
        var u = await app.CreateUserAsync($"mmch.dat.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        return (await app.LoggedInAsync(u), u);
    }

    private static async Task<HttpResponseMessage> ChangeAsync(HttpClient client, Guid caseId, string date, long? version = null)
    {
        var url = $"/Mmch/Cases/{caseId}";
        var v = version ?? Version(await client.GetStringAsync(url));
        return await client.PostFormAsync($"{url}?handler=ShredDate", new()
        {
            ["NewShredDate"] = date, ["InfoVersion"] = v.ToString(),
        }, tokenFrom: url);
    }

    [Fact]
    public async Task Formular_ma_kalendar_s_minimem_zitra_a_bez_duvodu()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddYears(3));
        var (mmch, _) = await MmchAsync();
        var html = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}");
        Assert.Matches($"<input id=\"NewShredDate\" name=\"NewShredDate\" type=\"date\" min=\"{Iso(Today.AddDays(1))}\"", html);
        Assert.DoesNotContain("ShredYearReason", html);
        Assert.DoesNotContain("Důvod změny", html);
        Assert.DoesNotContain("NewShredYear", html);
    }

    [Fact]
    public async Task Mmch_zmeni_datum_protokol_a_PCR_udaj_zustavaji_audit_kdo_kdy_staré_a_nové()
    {
        var original = Today.AddYears(3);
        var c = await app.SubmittedCaseAsync(received: true, shredDate: original);
        var (mmch, user) = await MmchAsync();
        var newDate = Today.AddYears(7).AddDays(12);

        var res = await ChangeAsync(mmch, c.Id, Iso(newDate));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        var stored = (await app.GetCaseAsync(c.Id))!;
        Assert.Equal(newDate, stored.ShredDate);
        Assert.Equal(original, stored.InitialShredDate);
        var snapshot = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.SnapshotJson).SingleAsync());
        Assert.DoesNotContain(Iso(newDate), snapshot);

        var change = await app.Db(db => db.ShredYearChanges.SingleAsync(x => x.CaseId == c.Id));
        Assert.Equal((original, newDate, original.Year, newDate.Year, (string?)null, user.Id),
            (change.OldDate!.Value, change.NewDate!.Value, change.OldYear, change.NewYear, change.Reason, change.ChangedById));
        var ev = await app.Db(db => db.AuditEvents.SingleAsync(e => e.Action == AuditService.Actions.ShredDateChanged && e.CaseId == c.Id));
        Assert.Equal(user.Id, ev.UserId);
        Assert.True(ev.At > DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.Equal($"datum skartace {AppTime.FormatDate(original)} → {AppTime.FormatDate(newDate)}", ev.Detail);

        var detail = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}");
        Assert.Contains($"{AppTime.FormatDate(newDate)} (upraveno MMCH, v protokolu {AppTime.FormatDate(original)})", detail);
        Assert.Contains(user.FullName, detail);
        var history = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=historie");
        Assert.Contains($"Datum skartace změněno z {AppTime.FormatDate(original)} na {AppTime.FormatDate(newDate)}", history);
        Assert.Contains(user.FullName, history);

        var list = await mmch.GetStringAsync($"/Mmch/Cases?q={newDate.Year}");
        Assert.Contains(stored.CaseNumber, list);
        Assert.Contains("upraveno MMCH", list);

        // Opakované odeslání stejného data nic nepřidá.
        await ChangeAsync(mmch, c.Id, Iso(newDate));
        Assert.Equal(1, await app.Db(db => db.ShredYearChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task PCR_zmenu_nevidi()
    {
        var (_, pcr, draft) = await app.ReadyDraftAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(draft.Id)).StatusCode);
        var pcrDate = (await app.GetCaseAsync(draft.Id))!.ShredDate!.Value;
        var (mmch, _) = await MmchAsync();
        var secret = Today.AddYears(33).AddDays(3);
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(mmch, draft.Id, Iso(secret))).StatusCode);

        var html = await pcr.GetStringAsync($"/Pcr/Cases/{draft.Id}");
        Assert.Contains(AppTime.FormatDate(pcrDate), html);
        Assert.DoesNotContain(AppTime.FormatDate(secret), html);
        Assert.DoesNotContain("upraveno", html);
        Assert.DoesNotContain(AppTime.FormatDate(secret), await pcr.GetStringAsync("/Pcr/Cases"));
        Assert.DoesNotContain(AppTime.FormatDate(secret), await pcr.GetStringAsync("/"));
    }

    [Theory]
    [InlineData("0", "musí být v budoucnosti")]
    [InlineData("-10", "musí být v budoucnosti")]
    [InlineData("y51", "nejpozději")]
    [InlineData("abc", "platné datum")]
    [InlineData("31.12.2030", "platné datum")]
    [InlineData("", "Zvolte nové datum")]
    public async Task Neplatne_datum_se_odmitne(string input, string message)
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddYears(3));
        var (mmch, _) = await MmchAsync();
        var value = input switch
        {
            "y51" => Iso(Today.AddYears(51)),
            _ when int.TryParse(input, out var days) => Iso(Today.AddDays(days)),
            _ => input,
        };
        var res = await ChangeAsync(mmch, c.Id, value);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(message, await res.Content.ReadAsStringAsync());
        Assert.Equal(Today.AddYears(3), (await app.GetCaseAsync(c.Id))!.ShredDate);
        Assert.Equal(0, await app.Db(db => db.ShredYearChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task Zitra_je_nejdrivejsi_povolene_datum()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddYears(3));
        var (mmch, _) = await MmchAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(mmch, c.Id, Iso(Today.AddDays(1)))).StatusCode);
        Assert.Equal(Today.AddDays(1), (await app.GetCaseAsync(c.Id))!.ShredDate);
    }

    [Fact]
    public async Task Soubezna_uprava_se_neprepise()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddYears(3));
        var (first, _) = await MmchAsync();
        var (second, _) = await MmchAsync();
        var url = $"/Mmch/Cases/{c.Id}";
        var staleVersion = Version(await second.GetStringAsync(url));

        Assert.Equal(HttpStatusCode.Redirect, (await first.PostFormAsync($"{url}?handler=Info", new()
        {
            ["EspisNumber"] = "SYNT-ESPIS-1", ["Note"] = "", ["InfoVersion"] = Version(await first.GetStringAsync(url)).ToString(),
        }, tokenFrom: url)).StatusCode);

        var res = await ChangeAsync(second, c.Id, Iso(Today.AddYears(9)), staleVersion);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("mezitím změnil jiný pracovník", await res.Content.ReadAsStringAsync());
        Assert.Equal(Today.AddYears(3), (await app.GetCaseAsync(c.Id))!.ShredDate);
    }

    [Theory]
    [InlineData(Roles.Pcr)]
    [InlineData(Roles.Admin)]
    public async Task PCR_ani_admin_datum_zmenit_nesmi(string role)
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddYears(3));
        var user = await app.CreateUserAsync($"dat.{role}.{Guid.NewGuid():N}"[..20], role);
        var other = await app.LoggedInAsync(user);
        var res = await other.PostFormAsync($"/Mmch/Cases/{c.Id}?handler=ShredDate", new()
        {
            ["NewShredDate"] = Iso(Today.AddYears(20)), ["InfoVersion"] = "0",
        }, tokenFrom: "/");
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
            || (res.StatusCode == HttpStatusCode.Redirect && res.Headers.Location!.OriginalString.Contains("/Account/AccessDenied")),
            $"{res.StatusCode} {res.Headers.Location}");

        // Obrana v hloubce: i přímé volání služby ověří přístup MMCH.
        var (r, _) = await app.WithScopeAsync(async sp =>
        {
            var principal = await sp.GetRequiredService<Microsoft.AspNetCore.Identity.IUserClaimsPrincipalFactory<AppUser>>().CreateAsync(user);
            return await sp.GetRequiredService<MmchCaseService>().ChangeShredDateAsync(principal, c.Id, Today.AddYears(20), 0);
        });
        Assert.Equal(MmchResult.NotFound, r);
        Assert.Equal(Today.AddYears(3), (await app.GetCaseAsync(c.Id))!.ShredDate);
        Assert.Equal(0, await app.Db(db => db.ShredYearChanges.CountAsync(x => x.CaseId == c.Id)));
    }

    [Fact]
    public async Task Skartace_pocita_se_zmenenym_datem_a_vymaz_zustava_vypnuty()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddDays(-10));
        async Task<bool> IsDue() => await app.WithScopeAsync(sp => sp.GetRequiredService<RetentionService>().Due().AnyAsync(x => x.Id == c.Id));
        Assert.True(await IsDue());

        var (mmch, _) = await MmchAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeAsync(mmch, c.Id, Iso(Today.AddYears(1)))).StatusCode);
        Assert.False(await IsDue());

        var number = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.Number).SingleAsync());
        var (_, admin) = await app.AdminAsync();
        Assert.Contains("upraveno MMCH", await admin.GetStringAsync("/Admin/Retention"));
        Assert.DoesNotContain(number, await admin.GetStringAsync("/Admin/Retention?stav=termin"));

        var o = new StringWriter();
        await CliCommands.RunAsync(app.Services, ["retention-report"], o, new StringWriter());
        Assert.DoesNotContain(number, o.ToString());

        await app.WithScopeAsync(sp => sp.GetRequiredService<ShredJob>().RunAsync());
        Assert.NotNull(await app.GetCaseAsync(c.Id));
    }

    /// <summary>Starší změny roku (do 0.9.x, s důvodem) se v historii zobrazují dál.</summary>
    [Fact]
    public async Task Starsi_zmena_roku_s_duvodem_zustava_v_historii()
    {
        var c = await app.SubmittedCaseAsync(received: true, shredDate: Today.AddYears(3));
        var (mmch, user) = await MmchAsync();
        await app.Db(async db =>
        {
            db.ShredYearChanges.Add(new ShredYearChange { CaseId = c.Id, OldYear = 2030, NewYear = 2032, Reason = "Starý důvod (syntetické)", ChangedAt = DateTimeOffset.UtcNow.AddDays(-1), ChangedById = user.Id });
            await db.SaveChangesAsync();
            return 0;
        });
        var history = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=historie");
        Assert.Contains("Rok skartace změněn z 2030 na 2032", history);
        Assert.Contains("Starý důvod (syntetické)", history);
    }
}
