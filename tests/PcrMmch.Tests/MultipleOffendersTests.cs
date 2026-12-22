using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;
using PcrMmch.Web.Services.Mail;
using UglyToad.PdfPig;

namespace PcrMmch.Tests;

/// <summary>
/// Více přestupců u jednoho případu (0.14.0): formulář (přidat / odebrat řádek bez uložení), validace, uložení v pořadí,
/// audit bez jmen, zobrazení v detailu a přehledech („a další N“), vyhledávání podle libovolného přestupce, snímek
/// schématu 5, PDF protokol, avízo bez osobních údajů. Jen syntetická data.
/// </summary>
public class MultipleOffendersTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    private static string Unique(string prefix) => $"{prefix}.{Guid.NewGuid():N}"[..20];

    private static Dictionary<string, string> Form(params (string Surname, string Given, string Born)[] offenders)
    {
        var f = new Dictionary<string, string>
        {
            ["Input.CaseNumber"] = "KRPU-" + Random.Shared.Next(100000, 999999) + "/TČ-2026",
            ["Input.OffenseKind"] = "Traffic",
            ["Input.Title"] = "Syntetický případ více osob",
        };
        for (var i = 0; i < offenders.Length; i++)
        {
            f[$"Input.Offenders[{i}].Surname"] = offenders[i].Surname;
            f[$"Input.Offenders[{i}].GivenName"] = offenders[i].Given;
            f[$"Input.Offenders[{i}].BirthDate"] = offenders[i].Born;
        }
        return f;
    }

    private static Guid IdFromLocation(HttpResponseMessage res) => Guid.Parse(res.Headers.Location!.OriginalString.Split('/')[3]);

    private async Task<(AppUser User, HttpClient Client)> PcrAsync()
    {
        var u = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        return (u, await app.LoggedInAsync(u));
    }

    private Task<List<CaseOffender>> OffendersAsync(Guid caseId) =>
        app.Db(db => db.Set<CaseOffender>().AsNoTracking().Where(o => o.CaseId == caseId).OrderBy(o => o.Position).ToListAsync());

    [Fact]
    public async Task Pridat_a_odebrat_radek_nic_neulozi_a_jeden_radek_vzdy_zustane()
    {
        var (_, client) = await PcrAsync();
        var before = await app.Db(db => db.Cases.CountAsync());

        var res = await client.PostFormAsync("/Pcr/Cases/New?handler=AddOffender", Form(("Vzorová", "Eva", "")), tokenFrom: "/Pcr/Cases/New");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("name=\"Input.Offenders[1].Surname\"", html);
        Assert.Contains("value=\"Vzorová\"", html);          // vyplněný řádek zůstal
        Assert.Contains("Přestupce 2", html);
        Assert.Contains("Odebrat", html);
        Assert.Contains("Přidat dalšího přestupce", html);
        Assert.Equal(before, await app.Db(db => db.Cases.CountAsync()));

        // Odebrání prvního ze dvou → zůstane druhý; odebrání posledního → prázdný řádek (alespoň jeden).
        var two = Form(("Vzorová", "Eva", ""), ("Ukázkový", "Petr", ""));
        res = await client.PostFormAsync("/Pcr/Cases/New?handler=RemoveOffender&index=0", two, tokenFrom: "/Pcr/Cases/New");
        html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("value=\"Ukázkový\"", html);
        Assert.DoesNotContain("value=\"Vzorová\"", html);
        Assert.DoesNotContain("Input.Offenders[1].Surname", html);
        Assert.DoesNotContain(">Odebrat<", html);           // jediný řádek nejde odebrat

        res = await client.PostFormAsync("/Pcr/Cases/New?handler=RemoveOffender&index=0", Form(("Vzorová", "", "")), tokenFrom: "/Pcr/Cases/New");
        html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("name=\"Input.Offenders[0].Surname\"", html);
        Assert.DoesNotContain("value=\"Vzorová\"", html);
        Assert.Equal(before, await app.Db(db => db.Cases.CountAsync()));
    }

    /// <summary>
    /// Po „Přidat dalšího přestupce“ zůstane prohlížeč na adrese s ?handler=AddOffender – hlavní formulář proto musí mít
    /// vlastní action (jinak by „Uložit a pokračovat“ jen přidal další řádek). Zjištěno v E2E.
    /// </summary>
    [Fact]
    public async Task Po_pridani_radku_formular_uklada_a_tlacitka_maji_spravnou_adresu()
    {
        var (_, client) = await PcrAsync();
        var res = await client.PostFormAsync("/Pcr/Cases/New?handler=AddOffender", Form(("Vzorová", "", "")), tokenFrom: "/Pcr/Cases/New");
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("<form method=\"post\" novalidate action=\"/Pcr/Cases/New\">", html);
        Assert.Contains("formaction=\"/Pcr/Cases/New?handler=AddOffender\"", html);
        Assert.Contains("formaction=\"/Pcr/Cases/New?index=1&amp;handler=RemoveOffender\"", html);

        // Úprava: tlačítka nesou id případu, přidání řádku na úpravě funguje a hlavní formulář ukládá.
        res = await client.PostFormAsync("/Pcr/Cases/New", Form(("Vzorová", "", "")));
        var id = IdFromLocation(res);
        var edit = await client.GetStringAsync($"/Pcr/Cases/{id}/Edit");
        Assert.Contains($"formaction=\"/Pcr/Cases/{id}/Edit?handler=AddOffender\"", edit);
        Assert.Contains($"action=\"/Pcr/Cases/{id}/Edit\"", edit);
        var version = System.Text.RegularExpressions.Regex.Match(edit, "name=\"Input.Version\" value=\"(\\d+)\"").Groups[1].Value;
        var form = Form(("Vzorová", "", ""));
        form["Input.Version"] = version;
        res = await client.PostFormAsync($"/Pcr/Cases/{id}/Edit?handler=AddOffender", form, tokenFrom: $"/Pcr/Cases/{id}/Edit");
        html = await res.Content.ReadAsStringAsync();
        Assert.Contains("name=\"Input.Offenders[1].Surname\"", html);
        Assert.Contains($"action=\"/Pcr/Cases/{id}/Edit\"", html);
        Assert.Contains($"formaction=\"/Pcr/Cases/{id}/Edit?index=1&amp;handler=RemoveOffender\"", html);
        Assert.Single(await OffendersAsync(id));   // přidání řádku nic neuložilo
    }

    [Fact]
    public async Task Validace_vyzaduje_prijmeni_u_kazdeho_vyplneneho_radku_a_aspon_jednoho_prestupce()
    {
        var (_, client) = await PcrAsync();
        var before = await app.Db(db => db.Cases.CountAsync());

        var res = await client.PostFormAsync("/Pcr/Cases/New", Form(("Vzorová", "", ""), ("", "Jen jméno", "")));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("Zadejte příjmení přestupce.", html);

        res = await client.PostFormAsync("/Pcr/Cases/New", Form(("", "", ""), ("", "", "")));
        Assert.Contains("Zadejte příjmení přestupce.", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));

        res = await client.PostFormAsync("/Pcr/Cases/New", Form(("Vzorová", "", ""), ("Ukázkový", "", "2999-01-01")));
        Assert.Contains("Datum narození nesmí být v budoucnosti.", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));

        var tooMany = Form(Enumerable.Range(1, CaseRules.OffendersMax + 1).Select(i => ($"Osoba{i}", "", "")).ToArray());
        res = await client.PostFormAsync("/Pcr/Cases/New", tooMany);
        Assert.Contains($"nejvýše {CaseRules.OffendersMax} přestupců", WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync()));
        Assert.Equal(before, await app.Db(db => db.Cases.CountAsync()));
    }

    [Fact]
    public async Task Ulozi_vice_prestupcu_v_poradi_prazdne_radky_vynecha_a_uprava_se_audituje_bez_jmen()
    {
        var (_, client) = await PcrAsync();
        var res = await client.PostFormAsync("/Pcr/Cases/New",
            Form((" Vzorová ", "Eva", "1985-04-03"), ("", "", ""), ("Ukázkový", "", ""), ("Modelový", "Jan", "")));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var id = IdFromLocation(res);

        var saved = await OffendersAsync(id);
        Assert.Equal([("Vzorová", "Eva", (DateOnly?)new DateOnly(1985, 4, 3)), ("Ukázkový", null, null), ("Modelový", "Jan", null)],
            saved.Select(o => (o.Surname, o.GivenName, o.BirthDate)));
        Assert.Equal([0, 1, 2], saved.Select(o => o.Position));
        var created = Assert.Single(await app.AuditForCaseAsync(id));
        Assert.DoesNotContain("Vzorová", created.Detail ?? "");

        // Úprava: odebrání prostředního (z formuláře zmizí) a přidání nového na konec.
        var edit = await client.GetStringAsync($"/Pcr/Cases/{id}/Edit");
        Assert.Contains("value=\"Ukázkový\"", WebUtility.HtmlDecode(edit));
        var form = Form(("Vzorová", "Eva", "1985-04-03"), ("Modelový", "Jan", ""), ("Zkušební", "Iva", ""));
        form["Input.Version"] = System.Text.RegularExpressions.Regex.Match(edit, "name=\"Input.Version\" value=\"(\\d+)\"").Groups[1].Value;
        form["Input.CaseNumber"] = (await app.GetCaseAsync(id))!.CaseNumber;
        form["Input.Title"] = "Syntetický případ více osob";
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostFormAsync($"/Pcr/Cases/{id}/Edit", form)).StatusCode);
        Assert.Equal(["Vzorová", "Modelový", "Zkušební"], (await OffendersAsync(id)).Select(o => o.Surname));

        var ev = (await app.AuditForCaseAsync(id)).Single(a => a.Action == AuditService.Actions.CaseUpdated);
        Assert.Equal("změněno: přestupci", ev.Detail);
        foreach (var name in new[] { "Vzorová", "Modelový", "Zkušební", "Ukázkový" })
            Assert.DoesNotContain(name, ev.Detail);

        // Krok 3: kontrola zobrazí všechny přestupce.
        var review = WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases/{id}/Review"));
        Assert.Contains("Přestupce 1", review);
        Assert.Contains("VZOROVÁ Eva, nar. 3. 4. 1985", review);
        Assert.Contains("Přestupce 3", review);
        Assert.Contains("ZKUŠEBNÍ Iva", review);
    }

    [Fact]
    public async Task Odeslani_snimek_PDF_detail_prehled_a_hledani_obsahuji_vsechny_avizo_zadneho()
    {
        var (_, client) = await PcrAsync();
        var second = "Hledaný" + Random.Shared.Next(1000, 9999);
        var res = await client.PostFormAsync("/Pcr/Cases/New",
            Form(("Vzorová", "Eva", "1985-04-03"), (second, "Petr", "1979-11-30"), ("Ukázkový", "", "")));
        var id = IdFromLocation(res);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(id, "kamera.mp4", FakeVideo.Mp4())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(id)).StatusCode);

        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == id));
        var snap = HandoverSnapshot.FromJson(h.SnapshotJson);
        Assert.Equal(5, snap.Schema);
        Assert.Equal([("Vzorová", "Eva"), (second, "Petr"), ("Ukázkový", null)], snap.Case.Offenders!.Select(o => (o.Surname, o.GivenName)));
        Assert.Equal(new DateOnly(1979, 11, 30), snap.Case.Offenders![1].BirthDate);
        Assert.Equal(("Vzorová", "Eva"), (snap.Case.OffenderSurname, snap.Case.OffenderGivenName));   // čtenáři starších schémat
        Assert.Equal($"VZOROVÁ Eva; {second.ToUpperInvariant()} Petr; UKÁZKOVÝ", snap.Case.OffenderInfo);

        using (var doc = PdfDocument.Open(await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey))))
        {
            var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains("Přestupce 1", text);
            Assert.Contains("VZOROVÁ Eva, nar. 3. 4. 1985", text);
            Assert.Contains($"{second.ToUpperInvariant()} Petr, nar. 30. 11. 1979", text);
            Assert.Contains("UKÁZKOVÝ", text);
        }

        // PČR detail po odeslání (jen čtení) – všichni.
        var pcrDetail = WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases/{id}"));
        Assert.Contains($"{second.ToUpperInvariant()} Petr", pcrDetail);

        // MMCH: detail se všemi, přehled s prvním a „a další 2“, hledání podle druhého přestupce (i podle jména).
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync(Unique("mmch"), Roles.Mmch));
        var detail = WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{id}"));
        Assert.Contains("VZOROVÁ Eva, nar. 3. 4. 1985", detail);
        Assert.Contains($"{second.ToUpperInvariant()} Petr, nar. 30. 11. 1979", detail);
        Assert.Contains("Přestupce 3", detail);

        var list = WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases?q={Uri.EscapeDataString(second)}"));
        Assert.Contains(h.Number, list);
        Assert.Contains("VZOROVÁ Eva", list);
        Assert.Contains("a další 2", list);
        Assert.DoesNotContain($"{second.ToUpperInvariant()} Petr", list);   // v přehledu jen první
        Assert.DoesNotContain(h.Number, WebUtility.HtmlDecode(await mmch.GetStringAsync("/Mmch/Cases?q=Neexistujici-prijmeni-xyz")));

        var pcrList = WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases?q={Uri.EscapeDataString(second.ToLowerInvariant())}"));
        Assert.Contains("a další 2", pcrList);
        Assert.Contains(snap.Case.CaseNumber, pcrList);

        // Avízo: žádný přestupce (pravidlo aplikace – v e-mailu jen číslo předání, čas, počet souborů a odkaz).
        await app.WithScopeAsync(sp => sp.GetRequiredService<OutboxService>().ProcessDueAsync());
        var mails = await app.Db(db => db.OutboxEmails.AsNoTracking().Where(m => m.CaseId == id).ToListAsync());
        Assert.NotEmpty(mails);
        foreach (var m in mails)
            foreach (var name in new[] { "Vzorová", "VZOROVÁ", second, second.ToUpperInvariant(), "Ukázkový", "UKÁZKOVÝ" })
            {
                Assert.DoesNotContain(name, m.Body);
                Assert.DoesNotContain(name, m.Subject);
            }
        Assert.DoesNotContain((await app.AuditForCaseAsync(id)), e => (e.Detail ?? "").Contains(second) || (e.Target ?? "").Contains(second));
    }

    [Fact]
    public async Task Smazani_konceptu_smaze_i_prestupce()
    {
        var (user, client) = await PcrAsync();
        var res = await client.PostFormAsync("/Pcr/Cases/New", Form(("Vzorová", "", ""), ("Ukázkový", "", "")));
        var id = IdFromLocation(res);
        Assert.Equal(2, (await OffendersAsync(id)).Count);
        var edit = await client.GetStringAsync($"/Pcr/Cases/{id}/Edit");
        var version = System.Text.RegularExpressions.Regex.Match(edit, "name=\"Input.Version\" value=\"(\\d+)\"").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostFormAsync($"/Pcr/Cases/{id}/Edit?handler=Delete",
            new() { ["Input.Version"] = version }, tokenFrom: $"/Pcr/Cases/{id}/Edit")).StatusCode);
        Assert.Null(await app.GetCaseAsync(id));
        Assert.Empty(await OffendersAsync(id));
    }
}

/// <summary>Migrace 0.14.0 (vlastní databáze): převod přestupce z cases do case_offenders bez ztráty a zpět.</summary>
public class OffendersTableMigrationTests(AppFactory app) : IClassFixture<AppFactory>
{
    private const string BeforeMigration = "20261219072839_Podatelna";

    private Task MigrateAsync(string? target = null) => app.Db(async db =>
    {
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
        await migrator.MigrateAsync(target);
        return 0;
    });

    private async Task<T> ScalarAsync<T>(string sql, Guid id)
    {
        await using var conn = new NpgsqlConnection(app.Db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Stavajici_prestupci_se_prevedou_jako_prvni_a_navrat_vrati_prvniho()
    {
        var owner = await app.CreateUserAsync("pcr.migrace14", Roles.Pcr);
        var a = await app.SeedCaseAsync(owner);
        var b = await app.SubmittedCaseAsync(received: true);

        await MigrateAsync(BeforeMigration);
        await using (var conn = new NpgsqlConnection(app.Db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                UPDATE cases SET offender_surname = 'Převodová', offender_given_name = 'Alena', offender_birth_date = '1970-05-06' WHERE id = @a;
                UPDATE cases SET offender_surname = 'Jen příjmení s textem z 0.9', offender_given_name = NULL, offender_birth_date = NULL WHERE id = @b;
                """, conn);
            cmd.Parameters.AddWithValue("a", a.Id);
            cmd.Parameters.AddWithValue("b", b.Id);
            await cmd.ExecuteNonQueryAsync();
        }
        var total = await ScalarAsync<long>("SELECT count(*) FROM cases WHERE @id = @id", Guid.Empty);
        await MigrateAsync();

        var ca = (await app.GetCaseAsync(a.Id))!;
        var oa = Assert.Single(ca.Offenders);
        Assert.Equal((0, "Převodová", "Alena", (DateOnly?)new DateOnly(1970, 5, 6)), (oa.Position, oa.Surname, oa.GivenName, oa.BirthDate));
        var ob = Assert.Single((await app.GetCaseAsync(b.Id))!.Offenders);
        Assert.Equal(("Jen příjmení s textem z 0.9", (string?)null, (DateOnly?)null), (ob.Surname, ob.GivenName, ob.BirthDate));
        Assert.Equal(total, await ScalarAsync<long>("SELECT count(DISTINCT case_id) FROM case_offenders WHERE @id = @id", Guid.Empty));
        // Staré sloupce zmizely.
        Assert.Equal(0L, await ScalarAsync<long>(
            "SELECT count(*) FROM information_schema.columns WHERE table_name = 'cases' AND column_name LIKE 'offender%' AND @id = @id", Guid.Empty));

        // Návrat (jen pro nouzi): první přestupce zpět do cases.
        await app.Db(db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO case_offenders (id, case_id, position, surname) VALUES (gen_random_uuid(), {0}, 1, 'Druhá')", a.Id));
        await MigrateAsync(BeforeMigration);
        Assert.Equal("Převodová", await ScalarAsync<string>("SELECT offender_surname FROM cases WHERE id = @id", a.Id));
        Assert.Equal("Alena", await ScalarAsync<string>("SELECT offender_given_name FROM cases WHERE id = @id", a.Id));
        await MigrateAsync();
    }
}
