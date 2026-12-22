using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Tests;

public static class UnitVisibilityHelpers
{
    /// <summary>Odeslaný případ daného uživatele PČR (upload jednoho videa a odeslání přes UI).</summary>
    public static async Task<Case> SubmittedCaseAsyncFor(this AppFactory app, AppUser user, HttpClient client)
    {
        var c = await app.SeedCaseAsync(user);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        return (await app.GetCaseAsync(c.Id))!;
    }
}

/// <summary>
/// Viditelnost PČR podle útvaru (Access:PcrVisibility=Unit, 0.12.1): kolegové z útvaru vidí a upravují koncepty
/// i odeslané případy útvaru (videa po odeslání nikdy), jiný útvar nevidí nic, přímé URL vrací 404 s auditem.
/// Jen syntetická data.
/// </summary>
public class UnitVisibilityTests(UnitVisibilityAppFactory app) : IClassFixture<UnitVisibilityAppFactory>
{
    private static string Name(string p) => $"{p}.{Guid.NewGuid():N}"[..20];

    private async Task<(AppUser User, HttpClient Client)> PcrAsync(PcrUnit? unit, string? fullName = null)
    {
        var u = await app.CreateUserAsync(Name("pcr"), Roles.Pcr);
        if (fullName is not null)
            await app.Db(db => db.Users.Where(x => x.Id == u.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.FullName, fullName)));
        await app.SetUnitAsync(u, unit);
        return (u, await app.LoggedInAsync(u));
    }

    private Task<PcrUnit> UnitAsync(string label) => app.CreateUnitAsync($"Syntetické {label} {Guid.NewGuid():N}"[..40]);

    /// <summary>Všechny adresy PČR, které se k případu vážou (GET).</summary>
    private static string[] PcrUrls(Guid id) =>
        [$"/Pcr/Cases/{id}", $"/Pcr/Cases/{id}/Edit", $"/Pcr/Cases/{id}/Videos", $"/Pcr/Cases/{id}/Review",
         $"/Pcr/Cases/{id}?handler=Protocol"];

    private static uint VersionFrom(string html) =>
        uint.Parse(Regex.Match(html, "name=\"Input.Version\" value=\"(\\d+)\"").Groups[1].Value);

    [Fact]
    public async Task Kolega_z_utvaru_vidi_upravi_doplni_a_odesle_koncept_ale_nesmaze_ho()
    {
        var unit = await UnitAsync("OOP");
        var (author, _) = await PcrAsync(unit, "Syntetický Autor");
        var (colleague, client) = await PcrAsync(unit);
        var draft = await app.SeedCaseAsync(author);
        Assert.Equal(unit.Id, (await app.GetCaseAsync(draft.Id))!.PcrUnitId);

        // Přehled i seznam: případ kolegy se sloupcem „Založil“.
        var list = WebUtility.HtmlDecode(await client.GetStringAsync("/Pcr/Cases"));
        Assert.Contains(draft.CaseNumber, list);
        Assert.Contains("<th>Založil</th>", list);
        Assert.Contains("Syntetický Autor", list);
        Assert.Contains(draft.CaseNumber, await client.GetStringAsync("/"));

        // Průvodce je dostupný, s upozorněním a auditem přístupu.
        var edit = WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases/{draft.Id}/Edit"));
        Assert.Contains("Rozpracovaný případ založil(a) Syntetický Autor", edit);
        Assert.DoesNotContain("Ano, smazat případ", edit);
        Assert.Contains(await app.AuditForCaseAsync(draft.Id), e => e.Action == AuditService.Actions.CaseViewed
            && e.UserName == colleague.UserName && e.Detail == "koncept jiného uživatele útvaru");

        // Úprava údajů kolegou.
        var res = await client.PostFormAsync($"/Pcr/Cases/{draft.Id}/Edit", new()
        {
            ["Input.OffenseKind"] = "Traffic", ["Input.CaseNumber"] = draft.CaseNumber, ["Input.Title"] = "Doplněno kolegou",
            ["Input.Offenders[0].Surname"] = draft.OffenderSurname, ["Input.Version"] = VersionFrom(edit).ToString(),
        }, tokenFrom: $"/Pcr/Cases/{draft.Id}/Edit");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("Doplněno kolegou", (await app.GetCaseAsync(draft.Id))!.Title);

        // Smazání jen autorem – kolegovi odmítnuto.
        var del = await client.PostFormAsync($"/Pcr/Cases/{draft.Id}/Edit?handler=Delete",
            new() { ["Input.Version"] = VersionFrom(await client.GetStringAsync($"/Pcr/Cases/{draft.Id}/Edit")).ToString() },
            tokenFrom: $"/Pcr/Cases/{draft.Id}/Edit");
        Assert.Contains("může smazat jen ten, kdo ho založil", WebUtility.HtmlDecode(await del.Content.ReadAsStringAsync()));
        Assert.NotNull(await app.GetCaseAsync(draft.Id));

        // Upload a odeslání kolegou; audit nese jméno kolegy.
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(draft.Id, "kolega.mp4", FakeVideo.Mp4())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(draft.Id)).StatusCode);
        var audit = await app.AuditForCaseAsync(draft.Id);
        Assert.Contains(audit, e => e.Action == AuditService.Actions.CaseSubmitted && e.UserName == colleague.UserName);
        Assert.Contains(audit, e => e.Action == AuditService.Actions.AttachmentUploaded && e.UserName == colleague.UserName);
    }

    [Fact]
    public async Task Jiny_utvar_nevidi_nic_a_prima_URL_vraci_404_s_auditem()
    {
        var unitA = await UnitAsync("OOP-A");
        var unitB = await UnitAsync("OOP-B");
        var (author, authorClient) = await PcrAsync(unitA);
        var (stranger, client) = await PcrAsync(unitB);
        var draft = await app.SeedCaseAsync(author);
        var submitted = await app.SubmittedCaseAsyncFor(author, authorClient);

        foreach (var c in new[] { draft, submitted })
        {
            Assert.DoesNotContain(c.CaseNumber, await client.GetStringAsync("/Pcr/Cases"));
            Assert.DoesNotContain(c.Title, await client.GetStringAsync($"/Pcr/Cases?q={Uri.EscapeDataString(c.CaseNumber)}"));
            Assert.DoesNotContain(c.CaseNumber, await client.GetStringAsync("/"));
            foreach (var url in PcrUrls(c.Id))
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        }
        Assert.Contains(await app.AuditForCaseAsync(draft.Id), e => e.Action == AuditService.Actions.AccessDenied && e.UserName == stranger.UserName);

        // POST na cizí případ (úprava, upload, odeslání) – 404, nic se nezmění.
        var token = await client.GetTokenAsync("/Pcr/Cases/New");
        var edit = await client.PostAsync($"/Pcr/Cases/{draft.Id}/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["Input.CaseNumber"] = "CIZI", ["Input.Title"] = "Cizí", ["Input.Offenders[0].Surname"] = "Cizí", ["Input.Version"] = "0",
        }));
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        var upload = new HttpRequestMessage(HttpMethod.Post, $"/Pcr/Cases/{draft.Id}/Attachments?name=cizi.mp4") { Content = new ByteArrayContent(FakeVideo.Mp4()) };
        upload.Content.Headers.ContentType = new("application/octet-stream");
        upload.Headers.Add("RequestVerificationToken", token);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(upload)).StatusCode);
        var submit = await client.PostAsync($"/Pcr/Cases/{draft.Id}/Review", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["Confirm"] = "true",
        }));
        Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);
        var after = (await app.GetCaseAsync(draft.Id))!;
        Assert.Equal(CaseStatus.Draft, after.Status);
        Assert.NotEqual("CIZI", after.CaseNumber);
        Assert.False(await app.Db(db => db.Attachments.AnyAsync(a => a.CaseId == draft.Id)));
    }

    [Fact]
    public async Task Odeslany_pripad_utvaru_kolega_cte_a_stahne_protokol_ale_videa_nikdy()
    {
        var unit = await UnitAsync("OOP");
        var (author, authorClient) = await PcrAsync(unit);
        var (_, client) = await PcrAsync(unit);
        var c = await app.SubmittedCaseAsyncFor(author, authorClient);
        var att = await app.Db(db => db.Attachments.AsNoTracking().FirstAsync(a => a.CaseId == c.Id));

        var detail = await client.GetStringAsync($"/Pcr/Cases/{c.Id}");
        Assert.Contains(c.CaseNumber, detail);
        var pdf = await client.GetAsync($"/Pcr/Cases/{c.Id}?handler=Protocol");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.ProtocolDownloaded);

        // Videa: v detailu PČR žádný odkaz, endpoint MMCH pro PČR zakázán (ani autor, ani kolega).
        Assert.DoesNotContain("/Videos/", detail);
        foreach (var cl in new[] { client, authorClient })
        {
            var res = await cl.GetAsync(MmchFileEndpoints.VideoUrl(c.Id, att.Id, download: true));
            Assert.NotEqual(HttpStatusCode.OK, res.StatusCode);
            Assert.NotEqual("video/mp4", res.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task Bez_utvaru_jen_vlastni_pripady_a_prerazeni_plati_hned()
    {
        var unitA = await UnitAsync("OOP-A");
        var unitB = await UnitAsync("OOP-B");
        var (lone, loneClient) = await PcrAsync(null);
        var (memberA, clientA) = await PcrAsync(unitA);
        var (memberB, _) = await PcrAsync(unitB);
        var loneCase = await app.SeedCaseAsync(lone);
        var caseA = await app.SeedCaseAsync(memberA);
        var caseB = await app.SeedCaseAsync(memberB);
        Assert.Null((await app.GetCaseAsync(loneCase.Id))!.PcrUnitId);

        // Bez útvaru: jen vlastní; jeho případ nevidí ani útvar A.
        var lonely = await loneClient.GetStringAsync("/Pcr/Cases");
        Assert.Contains(loneCase.CaseNumber, lonely);
        Assert.DoesNotContain(caseA.CaseNumber, lonely);
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/Pcr/Cases/{loneCase.Id}/Edit")).StatusCode);

        // Přeřazení A → B (platí okamžitě, bez nového přihlášení): vlastní starý případ vidí dál (zůstává útvaru A),
        // případy B nově ano, případy kolegů z A už ne.
        var (_, colleagueA) = await PcrAsync(unitA);
        var colleagueCase = await app.SeedCaseAsync((await app.Db(db => db.Users.AsNoTracking()
            .FirstAsync(u => u.UnitId == unitA.Id && u.Id != memberA.Id))));
        await app.SetUnitAsync(memberA, unitB);
        var moved = await clientA.GetStringAsync("/Pcr/Cases");
        Assert.Contains(caseA.CaseNumber, moved);
        Assert.Contains(caseB.CaseNumber, moved);
        Assert.DoesNotContain(colleagueCase.CaseNumber, moved);
        Assert.Contains(caseA.CaseNumber, await colleagueA.GetStringAsync("/Pcr/Cases"));
        Assert.Equal(unitA.Id, (await app.GetCaseAsync(caseA.Id))!.PcrUnitId);
    }

    [Fact]
    public async Task Novy_pripad_dostane_utvar_autora()
    {
        var unit = await UnitAsync("OOP");
        var (_, client) = await PcrAsync(unit);
        var res = await client.PostFormAsync("/Pcr/Cases/New", new()
        {
            ["Input.OffenseKind"] = "Traffic", ["Input.CaseNumber"] = "KRPU-UTVAR/2026", ["Input.Title"] = "Syntetický", ["Input.Offenders[0].Surname"] = "Modelová",
        }, tokenFrom: "/Pcr/Cases/New");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var id = Guid.Parse(Regex.Match(res.Headers.Location!.ToString(), "[0-9a-f-]{36}").Value);
        Assert.Equal(unit.Id, (await app.GetCaseAsync(id))!.PcrUnitId);
    }

    [Fact]
    public async Task Spravce_zalozi_prejmenuje_a_deaktivuje_utvar_s_auditem()
    {
        var (_, admin) = await app.AdminAsync();
        var name = $"Syntetické OOP {Guid.NewGuid():N}"[..30];
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostFormAsync("/Admin/Units?handler=Create", new() { ["Name"] = "  " + name.Replace(" ", "   ") + " " }, tokenFrom: "/Admin/Units")).StatusCode);
        var unit = await app.Db(db => db.PcrUnits.AsNoTracking().SingleAsync(u => u.Name == name));
        Assert.Contains("existuje", WebUtility.HtmlDecode(await (await admin.PostFormAsync("/Admin/Units?handler=Create",
            new() { ["Name"] = name.ToUpperInvariant() }, tokenFrom: "/Admin/Units")).Content.ReadAsStringAsync()));

        var (member, _) = await PcrAsync(unit);
        var renamed = name + " nové";
        await admin.PostFormAsync($"/Admin/Units?handler=Rename&id={unit.Id}", new() { ["Name"] = renamed }, tokenFrom: "/Admin/Units");
        Assert.Equal(renamed, await app.Db(db => db.Users.Where(u => u.Id == member.Id).Select(u => u.Unit).SingleAsync()));

        await admin.PostFormAsync($"/Admin/Units?handler=Active&id={unit.Id}&active=false", [], tokenFrom: "/Admin/Units");
        Assert.False(await app.Db(db => db.PcrUnits.Where(u => u.Id == unit.Id).Select(u => u.IsActive).SingleAsync()));
        var res = await app.WithScopeAsync(sp => sp.GetRequiredService<UserAdminService>()
            .CreateAsync(Name("pcr"), "Syntetický", null, Roles.Pcr, new UserProfile(unit.Id, null, null)));
        Assert.False(res.Ok);

        var actions = await app.Db(db => db.AuditEvents.AsNoTracking().Where(e => e.Target!.StartsWith(name)).Select(e => e.Action).ToListAsync());
        Assert.Contains(AuditService.Actions.UnitCreated, actions);
        Assert.Contains(AuditService.Actions.UnitRenamed, actions);
        Assert.Contains(AuditService.Actions.UnitDeactivated, actions);
        var page = WebUtility.HtmlDecode(await admin.GetStringAsync("/Admin/Units"));
        Assert.Contains("Viditelnost podle útvaru je zapnutá", page);
    }

    [Fact]
    public async Task Pcr_ani_Mmch_nespravuji_utvary()
    {
        var (_, pcr) = await PcrAsync(null);
        var r = await pcr.GetAsync("/Admin/Units");
        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
    }
}

/// <summary>Výchozí režim Own beze změny: kolega ze stejného útvaru případ nevidí.</summary>
public class UnitVisibilityOwnModeTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task V_rezimu_Own_kolega_z_utvaru_pripad_nevidi()
    {
        var unit = await app.CreateUnitAsync($"Syntetické OOP {Guid.NewGuid():N}"[..30]);
        var author = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var colleague = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        await app.SetUnitAsync(author, unit);
        await app.SetUnitAsync(colleague, unit);
        var c = await app.SeedCaseAsync(author);
        var client = await app.LoggedInAsync(colleague);
        Assert.DoesNotContain(c.CaseNumber, await client.GetStringAsync("/Pcr/Cases"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Pcr/Cases/{c.Id}/Edit")).StatusCode);
    }

    [Fact]
    public void Neplatna_hodnota_viditelnosti_zastavi_start()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("Access:PcrVisibility", "Utvar");
            b.UseSetting("ConnectionStrings:Default", app.Db.ConnectionString);
            b.UseSetting("Storage:Root", app.StorageRoot);
        });
        var ex = Assert.ThrowsAny<Exception>(() => factory.Services.GetRequiredService<IOptions<AccessOptions>>().Value);
        Assert.Contains("PcrVisibility", ex.ToString());
    }
}
