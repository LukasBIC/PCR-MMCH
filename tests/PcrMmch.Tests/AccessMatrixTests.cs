using System.Net;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;

namespace PcrMmch.Tests;

/// <summary>
/// Souhrnná přístupová matice (CLAUDE.md bod 3 a bod 8.3): pro každou roli a stav případu ověří, že
/// stránka, stažení ani změna neprojde tam, kde nemá – včetně přímých URL ke stažení a změn po předání.
/// </summary>
public class AccessMatrixTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static bool Allowed(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent;

    private static bool Denied(HttpResponseMessage r) =>
        r.StatusCode == HttpStatusCode.NotFound
        || (r.StatusCode == HttpStatusCode.Redirect && PathOf(r.Headers.Location!).StartsWith("/Account/", StringComparison.Ordinal));

    private static string PathOf(Uri u) => u.IsAbsoluteUri ? u.PathAndQuery : u.OriginalString;

    [Fact]
    public async Task Matice_cteni_podle_role_a_stavu()
    {
        var owner = await app.CreateUserAsync("matrix.owner", Roles.Pcr);
        var ownerClient = await app.LoggedInAsync(owner);
        var draft = await app.SeedCaseAsync(owner);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ownerClient.UploadAsync(draft.Id, "koncept.mp4", FakeVideo.Mp4())).StatusCode);
        var draftAtt = await app.Db(db => db.Attachments.AsNoTracking().FirstAsync(a => a.CaseId == draft.Id));

        // Odeslaný případ téhož vlastníka (přes UI).
        var sent = await app.SeedCaseAsync(owner);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ownerClient.UploadAsync(sent.Id, "odeslano.mp4", FakeVideo.Mp4())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await ownerClient.SubmitAsync(sent.Id)).StatusCode);
        var sentAtt = await app.Db(db => db.Attachments.AsNoTracking().FirstAsync(a => a.CaseId == sent.Id));

        var clients = new Dictionary<string, HttpClient>
        {
            ["anon"] = app.CreateBrowser(),
            ["owner"] = ownerClient,
            ["pcr-other"] = await app.LoggedInAsync(await app.CreateUserAsync("matrix.pcr2", Roles.Pcr)),
            ["mmch"] = await app.LoggedInAsync(await app.CreateUserAsync("matrix.mmch", Roles.Mmch)),
            ["admin"] = await app.LoggedInAsync(await app.CreateUserAsync("matrix.admin", Roles.Admin)),
        };

        // URL → kdo smí (200/206). Všichni ostatní musí dostat 404 nebo přesměrování na přihlášení/odepření.
        var matrix = new (string Url, string[] Allowed)[]
        {
            // rozpracovaný případ: jen vlastník (Access:PcrVisibility=Own)
            ($"/Pcr/Cases/{draft.Id}/Edit", ["owner"]),
            ($"/Pcr/Cases/{draft.Id}/Videos", ["owner"]),
            ($"/Pcr/Cases/{draft.Id}/Review", ["owner"]),
            ($"/Mmch/Cases/{draft.Id}", []),
            ($"/Mmch/Cases/{draft.Id}/Videos/{draftAtt.Id}", []),
            ($"/Mmch/Cases/{draft.Id}/Videos/{draftAtt.Id}?download=1", []),
            // odeslaný případ: PČR vlastník čte metadata a protokol, videa a evidenci MMCH ne
            ($"/Pcr/Cases/{sent.Id}", ["owner"]),
            ($"/Pcr/Cases/{sent.Id}?handler=Protocol", ["owner"]),
            ($"/Mmch/Cases/{sent.Id}", ["mmch"]),
            ($"/Mmch/Cases/{sent.Id}?tab=videa", ["mmch"]),
            ($"/Mmch/Cases/{sent.Id}?handler=Protocol", ["mmch"]),
            ($"/Mmch/Cases/{sent.Id}/Videos/{sentAtt.Id}", ["mmch"]),
            ($"/Mmch/Cases/{sent.Id}/Videos/{sentAtt.Id}?download=1", ["mmch"]),
            // seznamy a administrace
            ("/Pcr/Cases", ["owner", "pcr-other"]),
            ("/Mmch/Cases", ["mmch"]),
            ("/Admin/Users", ["admin"]),
            ("/Admin/Audit", ["admin"]),
            ("/Admin/Retention", ["admin"]),
            ("/Admin/Outbox", ["admin"]),
            // soubory nikdy přes statickou adresu
            ($"/{sentAtt.StorageKey}", []),
            ($"/data/{sentAtt.StorageKey}", []),
            ("/data/keys", []),
        };

        var failures = new List<string>();
        foreach (var (url, allowed) in matrix)
            foreach (var (who, client) in clients)
            {
                var r = await client.GetAsync(url);
                var ok = allowed.Contains(who) ? Allowed(r) : Denied(r);
                if (!ok) failures.Add($"{who} GET {url} → {(int)r.StatusCode} {r.Headers.Location}");
            }
        Assert.True(failures.Count == 0, string.Join("\n", failures));

        // Edit/Videos/Review odeslaného případu vlastníka jen přesměrují na detail (žádný formulář).
        foreach (var step in new[] { "Edit", "Videos", "Review" })
        {
            var r = await ownerClient.GetAsync($"/Pcr/Cases/{sent.Id}/{step}");
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.Equal($"/Pcr/Cases/{sent.Id}", r.Headers.Location!.OriginalString);
        }
        // Detail PČR po odeslání neobsahuje odkazy na videa.
        Assert.DoesNotContain("/Videos/", await ownerClient.GetStringAsync($"/Pcr/Cases/{sent.Id}"));
    }

    [Fact]
    public async Task Po_predani_nelze_menit_udaje_ani_prilohy()
    {
        var owner = await app.CreateUserAsync("lock.owner", Roles.Pcr);
        var client = await app.LoggedInAsync(owner);
        var c = await app.SeedCaseAsync(owner);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "puvodni.mp4", FakeVideo.Mp4())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);

        var before = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.Attachments).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        var att = before.Attachments.Single();
        var token = await client.GetTokenAsync("/Pcr/Cases/New");
        async Task<HttpResponseMessage> PostAsync(string url, Dictionary<string, string> f)
        {
            f["__RequestVerificationToken"] = token;
            return await client.PostAsync(url, new FormUrlEncodedContent(f));
        }

        // Úprava údajů, smazání případu, odebrání přílohy, opětovné odeslání, nový upload.
        await PostAsync($"/Pcr/Cases/{c.Id}/Edit", new()
        {
            ["Input.CaseNumber"] = "ZMENENO", ["Input.Title"] = "Změněno", ["Input.Offenders[0].Surname"] = "Změněno", ["Input.Version"] = "0",
        });
        await PostAsync($"/Pcr/Cases/{c.Id}/Edit?handler=Delete", new());
        await PostAsync($"/Pcr/Cases/{c.Id}/Videos?handler=Remove", new() { ["attachmentId"] = att.Id.ToString() });
        await PostAsync($"/Pcr/Cases/{c.Id}/Review", new() { ["Confirm"] = "true" });
        var upload = new HttpRequestMessage(HttpMethod.Post, $"/Pcr/Cases/{c.Id}/Attachments?name=dalsi.mp4") { Content = new ByteArrayContent(FakeVideo.Mp4()) };
        upload.Content.Headers.ContentType = new("application/octet-stream");
        upload.Headers.Add("RequestVerificationToken", token);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(upload)).StatusCode);

        // MMCH ani admin nemohou měnit údaje PČR (MMCH má jen převzetí a vlastní evidenci).
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync("lock.mmch", Roles.Mmch));
        var mmchToken = await mmch.GetTokenAsync($"/Mmch/Cases/{c.Id}");
        var r = await mmch.PostAsync($"/Pcr/Cases/{c.Id}/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.CaseNumber"] = "MMCH", ["Input.Title"] = "x", ["Input.Offenders[0].Surname"] = "x", ["__RequestVerificationToken"] = mmchToken,
        }));
        Assert.True(Denied(r));
        var mmchUpload = new HttpRequestMessage(HttpMethod.Post, $"/Pcr/Cases/{c.Id}/Attachments?name=x.mp4") { Content = new ByteArrayContent(FakeVideo.Mp4()) };
        mmchUpload.Content.Headers.ContentType = new("application/octet-stream");
        mmchUpload.Headers.Add("RequestVerificationToken", mmchToken);
        Assert.True(Denied(await mmch.SendAsync(mmchUpload)));

        var after = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.Attachments).Include(x => x.Handover).AsNoTracking().FirstAsync(x => x.Id == c.Id));
        Assert.Equal(before.CaseNumber, after.CaseNumber);
        Assert.Equal(before.Title, after.Title);
        Assert.Equal(before.OffenderName, after.OffenderName);
        Assert.Equal(before.ShredDate, after.ShredDate);
        Assert.Equal(CaseStatus.Submitted, after.Status);
        Assert.Equal([att.Id], after.Attachments.Select(a => a.Id));
        Assert.True(File.Exists(Path.Combine(app.StorageRoot, att.StorageKey)));
        Assert.Equal(1, await app.Db(db => db.Handovers.CountAsync(h => h.CaseId == c.Id)));
    }
}
