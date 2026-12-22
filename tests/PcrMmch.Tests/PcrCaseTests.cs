using System.Net;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

public class PcrCaseTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static string Unique(string prefix) => $"{prefix}.{Guid.NewGuid():N}"[..20];
    private Task<AppUser> NewPcrAsync() => app.CreateUserAsync(Unique("pcr"), Roles.Pcr);

    private static Dictionary<string, string> ValidForm(string? birthDate = null) => new()
    {
        ["Input.CaseNumber"] = "  KRPU-123456/TČ-2026  ",
        ["Input.OffenseKind"] = "Traffic",
        ["Input.Title"] = "Nedovolené stání vozidla",
        ["Input.Offenders[0].Surname"] = "  Modelová ",
        ["Input.Offenders[0].GivenName"] = "Osoba",
        ["Input.Offenders[0].BirthDate"] = birthDate ?? "1990-02-03",
        ["Input.Description"] = "Syntetický popis.",
    };

    private static Guid IdFromLocation(HttpResponseMessage res) =>
        Guid.Parse(res.Headers.Location!.OriginalString.Split('/')[3]);

    [Fact]
    public async Task Zalozeni_pripadu_ulozi_rozpracovany_pripad_a_audit_bez_osobnich_udaju()
    {
        var user = await NewPcrAsync();
        var client = await app.LoggedInAsync(user);

        var res = await client.PostFormAsync("/Pcr/Cases/New", ValidForm());
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Matches("^/Pcr/Cases/[0-9a-f-]{36}/Videos$", res.Headers.Location!.OriginalString);

        var id = IdFromLocation(res);
        var c = await app.GetCaseAsync(id);
        Assert.NotNull(c);
        Assert.Equal(CaseStatus.Draft, c.Status);
        Assert.Equal("KRPU-123456/TČ-2026", c.CaseNumber); // oříznuto
        Assert.Equal(user.Id, c.CreatedById);
        Assert.Equal(("Modelová", "Osoba", new DateOnly(1990, 2, 3)), (c.OffenderSurname, c.OffenderGivenName, c.OffenderBirthDate));
        Assert.Equal("MODELOVÁ Osoba", c.OffenderName);
        // Datum skartace se u rozpracovaného případu neurčuje (vznikne při odeslání).
        Assert.Null(c.ShredDate);
        Assert.Null(c.ShredYear);

        var ev = Assert.Single(await app.AuditForCaseAsync(id));
        Assert.Equal(AuditService.Actions.CaseCreated, ev.Action);
        Assert.Equal("KRPU-123456/TČ-2026", ev.Target);
        Assert.DoesNotContain("Modelová", (ev.Detail ?? "") + ev.Target);
    }

    [Fact]
    public async Task Neplatne_udaje_nezalozi_pripad()
    {
        var user = await NewPcrAsync();
        var client = await app.LoggedInAsync(user);

        var res = await client.PostFormAsync("/Pcr/Cases/New", new()
        {
            ["Input.CaseNumber"] = "", ["Input.Title"] = "", ["Input.Offenders[0].Surname"] = "", ["Input.Offenders[0].GivenName"] = "Jméno bez příjmení",
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("Zadejte číslo jednací.", html);
        Assert.Contains("Zadejte název případu.", html);
        Assert.Contains("Zadejte příjmení přestupce.", html);

        var future = await client.PostFormAsync("/Pcr/Cases/New", ValidForm(DateTime.UtcNow.AddYears(1).ToString("yyyy-MM-dd")));
        Assert.Contains("Datum narození nesmí být v budoucnosti.", await future.Content.ReadAsStringAsync());

        var list = await client.GetStringAsync("/Pcr/Cases");
        Assert.Contains("celkem 0", list);
    }

    [Fact]
    public async Task Jiny_uzivatel_PCR_pri_viditelnosti_Own_pripad_nevidi()
    {
        var owner = await NewPcrAsync();
        var other = await NewPcrAsync();
        var c = await app.SeedCaseAsync(owner);
        var client = await app.LoggedInAsync(other);

        foreach (var url in new[] { $"/Pcr/Cases/{c.Id}/Edit", $"/Pcr/Cases/{c.Id}/Videos", $"/Pcr/Cases/{c.Id}/Review", $"/Pcr/Cases/{c.Id}" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);

        // Ani přímý POST bez formuláře (token z jiné stránky) nic nezmění.
        var form = ValidForm();
        form["Input.Title"] = "Přepsáno cizím uživatelem";
        var post = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit", form, tokenFrom: "/Pcr/Cases/New");
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal(c.Title, (await app.GetCaseAsync(c.Id))!.Title);

        Assert.DoesNotContain(c.CaseNumber, await client.GetStringAsync("/Pcr/Cases"));
        Assert.DoesNotContain(c.CaseNumber, await client.GetStringAsync("/"));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.AccessDenied && !a.Success && a.UserId == other.Id);
    }

    [Theory]
    [InlineData(Roles.Mmch)]
    [InlineData(Roles.Admin)]
    public async Task Ostatni_role_nemaji_pristup_ke_strankam_PCR(string role)
    {
        var owner = await NewPcrAsync();
        var c = await app.SeedCaseAsync(owner);
        var client = await app.LoggedInAsync(await app.CreateUserAsync(Unique(role.ToLowerInvariant()), role));

        foreach (var url in new[] { "/Pcr/Cases", "/Pcr/Cases/New", $"/Pcr/Cases/{c.Id}/Edit", $"/Pcr/Cases/{c.Id}" })
        {
            var res = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.StartsWith("/Account/AccessDenied", res.Headers.Location!.PathAndQuery);
        }
        Assert.DoesNotContain(c.CaseNumber, await client.GetStringAsync("/"));
    }

    [Fact]
    public async Task Uprava_ulozi_zmeny_a_audit_obsahuje_jen_nazvy_poli()
    {
        var user = await NewPcrAsync();
        var c = await app.SeedCaseAsync(user);
        var client = await app.LoggedInAsync(user);

        var html = await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Edit");
        Assert.Contains(c.OffenderSurname, html);
        Assert.Contains("(určí se při odeslání)", html);
        Assert.DoesNotContain("Rok skartace", html);
        var form = new Dictionary<string, string>
        {
            ["Input.CaseNumber"] = c.CaseNumber, ["Input.OffenseKind"] = "General",
            ["Input.Title"] = "Upravený název", ["Input.Offenders[0].Surname"] = "Vzorová", ["Input.Offenders[0].GivenName"] = "Osoba",
            ["Input.Offenders[0].BirthDate"] = "1990-01-01",
            ["Input.Version"] = System.Text.RegularExpressions.Regex.Match(html, "name=\"Input.Version\" value=\"(\\d+)\"").Groups[1].Value,
        };
        var res = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit", form);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        var saved = (await app.GetCaseAsync(c.Id))!;
        Assert.Equal("Upravený název", saved.Title);
        Assert.Equal("VZOROVÁ Osoba", saved.OffenderName);
        var ev = (await app.AuditForCaseAsync(c.Id)).Single(a => a.Action == AuditService.Actions.CaseUpdated);
        Assert.Equal("změněno: Title, přestupci, OffenseKind", ev.Detail);
    }

    [Fact]
    public async Task Uprava_se_zastaralou_verzi_neprepise_cizi_zmenu()
    {
        var user = await NewPcrAsync();
        var c = await app.SeedCaseAsync(user);
        var client = await app.LoggedInAsync(user);

        var form = ValidForm();
        form["Input.Version"] = "1"; // verze, která neodpovídá aktuálnímu xmin
        var res = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit", form);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("změnil jiný uživatel", await res.Content.ReadAsStringAsync());
        Assert.Equal(c.Title, (await app.GetCaseAsync(c.Id))!.Title);
    }

    [Fact]
    public async Task Odeslany_pripad_je_pro_PCR_zamceny_a_jen_ke_cteni()
    {
        var user = await NewPcrAsync();
        var c = await app.SeedCaseAsync(user, CaseStatus.Submitted, AttachmentStatus.Complete);
        var client = await app.LoggedInAsync(user);

        foreach (var url in new[] { $"/Pcr/Cases/{c.Id}/Edit", $"/Pcr/Cases/{c.Id}/Videos", $"/Pcr/Cases/{c.Id}/Review" })
        {
            var res = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal($"/Pcr/Cases/{c.Id}", res.Headers.Location!.OriginalString);
        }

        var form = ValidForm();
        form["Input.Title"] = "Pokus o změnu po odeslání";
        var post = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit", form, tokenFrom: "/Pcr/Cases/New");
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        var del = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit?handler=Delete", [], tokenFrom: "/Pcr/Cases/New");
        Assert.Equal(HttpStatusCode.Redirect, del.StatusCode);
        var saved = await app.GetCaseAsync(c.Id);
        Assert.NotNull(saved);
        Assert.Equal(c.Title, saved.Title);

        var detail = await client.GetStringAsync($"/Pcr/Cases/{c.Id}");
        Assert.Contains("Pouze ke čtení", detail);
        Assert.Contains("Soubory po odeslání nepřístupné", detail);
        Assert.Contains(c.Handover!.Number, detail);
        Assert.DoesNotContain("<form method=\"post\" action=\"/Pcr", detail);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.CaseViewed && a.UserId == user.Id);
    }

    [Fact]
    public async Task Rekapitulace_ukaze_proc_nelze_odeslat()
    {
        var user = await NewPcrAsync();
        var client = await app.LoggedInAsync(user);

        var empty = await app.SeedCaseAsync(user);
        Assert.Contains("Přiložte alespoň jeden soubor (videozáznam nebo archiv ZIP).", await client.GetStringAsync($"/Pcr/Cases/{empty.Id}/Review"));

        var uploading = await app.SeedCaseAsync(user, CaseStatus.Draft, AttachmentStatus.Complete, AttachmentStatus.Uploading);
        var html = await client.GetStringAsync($"/Pcr/Cases/{uploading.Id}/Review");
        Assert.Contains("se ještě nahrává", html);
        Assert.DoesNotContain("Přiložte alespoň jeden", html);

        var ready = await app.SeedCaseAsync(user, CaseStatus.Draft, AttachmentStatus.Complete, AttachmentStatus.Failed);
        html = await client.GetStringAsync($"/Pcr/Cases/{ready.Id}/Review");
        Assert.DoesNotContain("Případ zatím nelze odeslat", html);
        Assert.Contains("Přiložené soubory (1)", html); // selhaný upload se nepočítá
        Assert.Contains(ready.OffenderName, html);
    }

    [Fact]
    public async Task Smazani_rozpracovaneho_pripadu_bez_priloh()
    {
        var user = await NewPcrAsync();
        var client = await app.LoggedInAsync(user);

        var withFile = await app.SeedCaseAsync(user, CaseStatus.Draft, AttachmentStatus.Complete);
        var blocked = await client.PostFormAsync($"/Pcr/Cases/{withFile.Id}/Edit?handler=Delete", [], tokenFrom: $"/Pcr/Cases/{withFile.Id}/Edit");
        Assert.Contains("přiložené videozáznamy", await blocked.Content.ReadAsStringAsync());
        Assert.NotNull(await app.GetCaseAsync(withFile.Id));

        var c = await app.SeedCaseAsync(user);
        var html = await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Edit");
        var version = System.Text.RegularExpressions.Regex.Match(html, "name=\"Input.Version\" value=\"(\\d+)\"").Groups[1].Value;
        var res = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Edit?handler=Delete", new() { ["Input.Version"] = version }, tokenFrom: $"/Pcr/Cases/{c.Id}/Edit");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Null(await app.GetCaseAsync(c.Id));
        Assert.Contains("byl smazán", await client.GetStringAsync(res.Headers.Location!.OriginalString));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), a => a.Action == AuditService.Actions.CaseDeleted);
    }

    [Fact]
    public async Task Seznam_umi_hledat_a_filtrovat()
    {
        var user = await NewPcrAsync();
        var draft = await app.SeedCaseAsync(user);
        var sent = await app.SeedCaseAsync(user, CaseStatus.Submitted, AttachmentStatus.Complete);
        var client = await app.LoggedInAsync(user);

        var all = await client.GetStringAsync("/Pcr/Cases");
        Assert.Contains(draft.CaseNumber, all);
        Assert.Contains(sent.CaseNumber, all);

        var drafts = await client.GetStringAsync("/Pcr/Cases?stav=rozpracovane");
        Assert.Contains(draft.CaseNumber, drafts);
        Assert.DoesNotContain(sent.CaseNumber, drafts);

        var search = await client.GetStringAsync("/Pcr/Cases?q=" + Uri.EscapeDataString(sent.Title[^6..]));
        Assert.Contains(sent.CaseNumber, search);
        Assert.DoesNotContain(draft.CaseNumber, search);

        // Zástupné znaky LIKE se berou doslova.
        Assert.Contains("Žádné případy neodpovídají", await client.GetStringAsync("/Pcr/Cases?q=%25"));
    }

    [Theory]
    [InlineData("/Pcr/Cases/New", "/Pcr/Cases/New")]
    [InlineData("/Pcr/Cases", "/Pcr/Cases")]
    [InlineData("/Pcr/Cases/0b6f6f8e-0000-0000-0000-000000000000/Edit", "/Pcr/Cases/New")]
    [InlineData("/Pcr/Cases/0b6f6f8e-0000-0000-0000-000000000000/Videos", "/Pcr/Cases/New")]
    [InlineData("/Pcr/Cases/0b6f6f8e-0000-0000-0000-000000000000/Review", "/Pcr/Cases/New")]
    [InlineData("/Pcr/Cases/0b6f6f8e-0000-0000-0000-000000000000", "/Pcr/Cases")]
    [InlineData("/", "/")]
    public void Navigace_zvyrazni_nejpresnejsi_polozku(string path, string expected) =>
        Assert.Equal(expected, Navigation.Active(Navigation.For(Roles.Pcr, new BrandingOptions()), path)?.Href);
}

public class PcrOrganizationVisibilityTests(OrganizationVisibilityAppFactory app) : IClassFixture<OrganizationVisibilityAppFactory>
{
    [Fact]
    public async Task Pri_viditelnosti_Organization_vidi_a_upravuje_kolega()
    {
        var owner = await app.CreateUserAsync("org.owner", Roles.Pcr);
        var colleague = await app.CreateUserAsync("org.colleague", Roles.Pcr);
        var c = await app.SeedCaseAsync(owner);
        var client = await app.LoggedInAsync(colleague);

        Assert.Contains(c.CaseNumber, await client.GetStringAsync("/Pcr/Cases"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Pcr/Cases/{c.Id}/Edit")).StatusCode);
    }
}

public class PcrNoViewAfterSubmitTests(NoViewAfterSubmitAppFactory app) : IClassFixture<NoViewAfterSubmitAppFactory>
{
    [Fact]
    public async Task Bez_PcrCanViewAfterSubmit_PCR_odeslany_pripad_nevidi()
    {
        var user = await app.CreateUserAsync("nview.pcr", Roles.Pcr);
        var draft = await app.SeedCaseAsync(user);
        var sent = await app.SeedCaseAsync(user, CaseStatus.Submitted, AttachmentStatus.Complete);
        var client = await app.LoggedInAsync(user);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Pcr/Cases/{sent.Id}")).StatusCode);
        var list = await client.GetStringAsync("/Pcr/Cases");
        Assert.DoesNotContain(sent.CaseNumber, list);
        Assert.Contains(draft.CaseNumber, list);
    }
}

public class CaseRulesTests
{
    private static Case Draft(params AttachmentStatus[] atts) => new()
    {
        CaseNumber = "ČJ-1", Title = "T", Offenders = [new CaseOffender { Surname = "O" }], Status = CaseStatus.Draft, OffenseKind = OffenseKind.Traffic,
        Attachments = atts.Select(s => new Attachment { Status = s }).ToList(),
    };

    [Fact]
    public void Pripraveny_pripad_nema_problemy() =>
        Assert.Empty(CaseRules.SubmissionProblems(Draft(AttachmentStatus.Complete, AttachmentStatus.Failed)));

    [Fact]
    public void Odeslany_pripad_nelze_odeslat_znovu()
    {
        var c = Draft(AttachmentStatus.Complete);
        c.Status = CaseStatus.Submitted;
        Assert.Contains("Případ už byl odeslán.", CaseRules.SubmissionProblems(c));
    }

    [Fact]
    public void Bez_prijmeni_nelze_odeslat()
    {
        var c = Draft(AttachmentStatus.Complete);
        c.Offenders[0].Surname = " ";
        Assert.Contains("Doplňte číslo jednací, název případu a příjmení přestupce.", CaseRules.SubmissionProblems(c));
    }

    /// <summary>Nové datum skartace (MMCH): nejdříve zítra, nejpozději za 50 let.</summary>
    [Theory]
    [InlineData("2026-12-16", false)]
    [InlineData("2026-12-17", true)]
    [InlineData("2076-12-16", true)]
    [InlineData("2076-12-17", false)]
    public void Datum_skartace(string date, bool ok) =>
        Assert.Equal(ok, CaseRules.ValidateShredDate(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), new DateOnly(2026, 12, 16)) is null);

    [Fact]
    public void Prestupce_PRIJMENI_Jmeno()
    {
        Assert.Equal("NOVÁKOVÁ-DVOŘÁKOVÁ Jana", CaseDisplay.OffenderName(" Nováková-Dvořáková ", " Jana"));
        Assert.Equal("NOVÁK", CaseDisplay.OffenderName("Novák", null));
        Assert.Equal("ŠŤASTNÝ Čeněk", CaseDisplay.OffenderName("šťastný", "Čeněk"));
    }

    /// <summary>Datum skartace = datum odeslání (místní) + N let; 29. 2. → 28. 2. v nepřestupném roce.</summary>
    [Theory]
    [InlineData("2026-12-15T10:00:00Z", 3, "2029-12-15")]
    [InlineData("2028-02-29T10:00:00Z", 3, "2031-02-28")]
    [InlineData("2028-02-29T10:00:00Z", 4, "2032-02-29")]
    [InlineData("2026-12-31T23:30:00Z", 3, "2030-01-01")]   // místně už 1. 1. 2027
    public void Datum_skartace_z_data_odeslani(string submitted, int years, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            AppTime.ShredDateAfterYears(DateTimeOffset.Parse(submitted, System.Globalization.CultureInfo.InvariantCulture), years));
}
