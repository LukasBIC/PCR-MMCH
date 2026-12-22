using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>Syntetický obsah s hlavičkami video formátů (nejde o skutečná videa).</summary>
public static class FakeVideo
{
    public static byte[] Mp4(int size = 64 * 1024) => Make(size, [0, 0, 0, 0x18, .."ftyp"u8, .."isom"u8]);
    public static byte[] MovLegacy(int size = 64 * 1024) => Make(size, [0, 0, 0, 0x08, .."wide"u8, 0, 0, 0, 0]);
    public static byte[] Avi(int size = 64 * 1024) => Make(size, [.."RIFF"u8, 0, 0, 0, 0, .."AVI "u8]);
    public static byte[] Mkv(int size = 64 * 1024) => Make(size, [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 1, 0x42, 0xF7, 0x81]);
    /// <summary>Syntetický záznam Dahua: první rámec „DHAV“ (hlavička rámce), novější export hlavičkou „DAHUA“.</summary>
    public static byte[] Dav(int size = 64 * 1024) => Make(size, [.."DHAV"u8, 0xFD, 0, 0, 0, 0x10, 0, 0, 0]);
    public static byte[] DavDahuaHeader(int size = 64 * 1024) => Make(size, [.."DAHUA"u8, 0, 0, 0, 0, 0, 0, 0]);
    public static byte[] Exe(int size = 64 * 1024) => Make(size, [.."MZ"u8, 0x90, 0, 3, 0, 0, 0, 4, 0, 0, 0]);

    private static byte[] Make(int size, byte[] header)
    {
        var b = new byte[size];
        Random.Shared.NextBytes(b);
        header.CopyTo(b, 0);
        return b;
    }
}

public static class UploadClient
{
    public static async Task<HttpResponseMessage> UploadAsync(this HttpClient client, Guid caseId, string name, byte[] content, bool withToken = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/Pcr/Cases/{caseId}/Attachments?name={Uri.EscapeDataString(name)}")
        {
            Content = new ByteArrayContent(content),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (withToken)
            req.Headers.Add("RequestVerificationToken", await client.GetTokenAsync($"/Pcr/Cases/{caseId}/Videos"));
        return await client.SendAsync(req);
    }

    public static ClaimsPrincipal Principal(AppUser user, string role = Roles.Pcr) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Role, role)], "test"));
}

public class UploadTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static string Unique(string prefix) => $"{prefix}.{Guid.NewGuid():N}"[..20];

    private async Task<List<Attachment>> AttachmentsAsync(Guid caseId) =>
        await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Attachments.AsNoTracking().Where(a => a.CaseId == caseId).ToListAsync());

    private string[] TempFiles() => Directory.GetFiles(Path.Combine(app.StorageRoot, "tmp"), "*.part");

    [Fact]
    public async Task Upload_ulozi_soubor_s_SHA256_a_atomicky_ho_presune()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var client = await app.LoggedInAsync(user);
        var content = FakeVideo.Mp4(3 * 1024 * 1024 + 17); // přes více 1MiB bloků

        var res = await client.UploadAsync(c.Id, "../../etc/kamera parkoviště 01.mp4", content);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var a = Assert.Single(await AttachmentsAsync(c.Id));
        Assert.Equal(AttachmentStatus.Complete, a.Status);
        Assert.Equal("kamera parkoviště 01.mp4", a.OriginalFileName); // bez cesty
        Assert.Equal(content.Length, a.SizeBytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), a.Sha256);
        Assert.Equal("video/mp4", a.ContentType);
        Assert.Equal($"files/{a.Id:N}", a.StorageKey); // interní název, ne původní

        var path = Path.Combine(app.StorageRoot, a.StorageKey);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
        Assert.Empty(TempFiles());

        var ev = (await app.AuditForCaseAsync(c.Id)).Single(e => e.Action == AuditService.Actions.AttachmentUploaded);
        Assert.Contains(a.Sha256!, ev.Detail);
        Assert.DoesNotContain("kamera", ev.Detail + ev.Target);

        // Krok 3 už nehlásí chybějící video.
        Assert.DoesNotContain("Případ zatím nelze odeslat", await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Review"));
    }

    public static TheoryData<string, byte[], string> PlatneTypy => new()
    {
        { "a.MP4", FakeVideo.Mp4(), "video/mp4" },
        { "b.mov", FakeVideo.Mp4(), "video/quicktime" },
        { "c.mov", FakeVideo.MovLegacy(), "video/quicktime" },
        { "d.avi", FakeVideo.Avi(), "video/x-msvideo" },
        { "e.mkv", FakeVideo.Mkv(), "video/x-matroska" },
    };

    [Theory]
    [MemberData(nameof(PlatneTypy))]
    public async Task Podporovane_typy_projdou(string name, byte[] content, string expectedType)
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var res = await (await app.LoggedInAsync(user)).UploadAsync(c.Id, name, content);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(expectedType, Assert.Single(await AttachmentsAsync(c.Id)).ContentType);
    }

    [Fact]
    public async Task Nepovolena_pripona_se_odmitne_bez_zalozeni_prilohy()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var res = await (await app.LoggedInAsync(user)).UploadAsync(c.Id, "video.exe", FakeVideo.Exe());
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
        Assert.Empty(await AttachmentsAsync(c.Id));
    }

    [Theory]
    [InlineData("prejmenovany.mp4")]
    [InlineData("prejmenovany.mkv")]
    public async Task Obsah_neodpovidajici_pripone_skonci_jako_Failed_a_uklidi_se(string name)
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var content = name.EndsWith(".mkv") ? FakeVideo.Mp4() : FakeVideo.Exe();
        var res = await (await app.LoggedInAsync(user)).UploadAsync(c.Id, name, content);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);

        var a = Assert.Single(await AttachmentsAsync(c.Id));
        Assert.Equal(AttachmentStatus.Failed, a.Status);
        Assert.Contains("neodpovídá", a.FailureReason);
        Assert.False(File.Exists(Path.Combine(app.StorageRoot, a.StorageKey)));
        Assert.DoesNotContain(TempFiles(), f => f.Contains(a.Id.ToString("N")));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.AttachmentUploadFailed);
    }

    [Fact]
    public async Task Upload_bez_antiforgery_tokenu_se_odmitne()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var res = await (await app.LoggedInAsync(user)).UploadAsync(c.Id, "a.mp4", FakeVideo.Mp4(), withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Empty(await AttachmentsAsync(c.Id));
    }

    [Fact]
    public async Task Cizi_uzivatel_a_jine_role_nemohou_nahravat()
    {
        var owner = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(owner);

        var other = await app.LoggedInAsync(await app.CreateUserAsync(Unique("pcr"), Roles.Pcr));
        // Token si cizí uživatel vezme z vlastní stránky – stránka cizího případu je pro něj 404.
        var req = new HttpRequestMessage(HttpMethod.Post, $"/Pcr/Cases/{c.Id}/Attachments?name=a.mp4") { Content = new ByteArrayContent(FakeVideo.Mp4()) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Headers.Add("RequestVerificationToken", await other.GetTokenAsync("/Pcr/Cases/New"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync(req)).StatusCode);

        var mmch = await app.LoggedInAsync(await app.CreateUserAsync(Unique("mmch"), Roles.Mmch));
        var req2 = new HttpRequestMessage(HttpMethod.Post, $"/Pcr/Cases/{c.Id}/Attachments?name=a.mp4") { Content = new ByteArrayContent(FakeVideo.Mp4()) };
        req2.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req2.Headers.Add("RequestVerificationToken", await mmch.GetTokenAsync("/"));
        var res2 = await mmch.SendAsync(req2);
        Assert.NotEqual(HttpStatusCode.Created, res2.StatusCode);

        Assert.Empty(await AttachmentsAsync(c.Id));
    }

    [Fact]
    public async Task K_odeslanemu_pripadu_nelze_nahravat_ani_odebirat()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user, CaseStatus.Submitted, AttachmentStatus.Complete);
        var principal = UploadClient.Principal(user);

        var up = await app.WithScopeAsync(sp => sp.GetRequiredService<UploadService>()
            .UploadAsync(principal, c.Id, "a.mp4", 1000, new MemoryStream(FakeVideo.Mp4(1000)), default));
        Assert.Equal(409, up.StatusCode);

        var existing = Assert.Single(await AttachmentsAsync(c.Id));
        var rm = await app.WithScopeAsync(sp => sp.GetRequiredService<UploadService>().RemoveAsync(principal, c.Id, existing.Id));
        Assert.Equal(409, rm.StatusCode);
        Assert.Single(await AttachmentsAsync(c.Id));
    }

    [Fact]
    public async Task Preruseny_upload_skonci_jako_Failed_bez_docasneho_souboru()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var content = FakeVideo.Mp4(2 * 1024 * 1024);
        var stream = new BreakingStream(content, breakAfter: 1024 * 1024 + 100);

        var r = await app.WithScopeAsync(sp => sp.GetRequiredService<UploadService>()
            .UploadAsync(UploadClient.Principal(user), c.Id, "a.mp4", content.Length, stream, default));
        Assert.Equal(400, r.StatusCode);

        var a = Assert.Single(await AttachmentsAsync(c.Id));
        Assert.Equal(AttachmentStatus.Failed, a.Status);
        Assert.Empty(TempFiles());
        Assert.False(File.Exists(Path.Combine(app.StorageRoot, a.StorageKey)));
    }

    [Fact]
    public async Task Neuplny_upload_se_neprijme()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var content = FakeVideo.Mp4(100_000);

        // Ohlášeno více bajtů, než přijde.
        var r = await app.WithScopeAsync(sp => sp.GetRequiredService<UploadService>()
            .UploadAsync(UploadClient.Principal(user), c.Id, "a.mp4", content.Length + 1, new MemoryStream(content), default));
        Assert.Equal(400, r.StatusCode);
        Assert.Contains("jen část", r.Message);

        // Přijde více bajtů, než bylo ohlášeno.
        var r2 = await app.WithScopeAsync(sp => sp.GetRequiredService<UploadService>()
            .UploadAsync(UploadClient.Principal(user), c.Id, "b.mp4", content.Length - 1, new MemoryStream(content), default));
        Assert.Equal(413, r2.StatusCode);

        Assert.All(await AttachmentsAsync(c.Id), a => Assert.Equal(AttachmentStatus.Failed, a.Status));
        Assert.Empty(TempFiles());
    }

    [Fact]
    public async Task Odebrani_prilohy_smaze_zaznam_i_soubor()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var client = await app.LoggedInAsync(user);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "a.mkv", FakeVideo.Mkv())).StatusCode);
        var a = Assert.Single(await AttachmentsAsync(c.Id));
        var path = Path.Combine(app.StorageRoot, a.StorageKey);
        Assert.True(File.Exists(path));

        var res = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Videos?handler=Remove&attachmentId={a.Id}", [], tokenFrom: $"/Pcr/Cases/{c.Id}/Videos");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Empty(await AttachmentsAsync(c.Id));
        Assert.False(File.Exists(path));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.AttachmentRemoved);
    }

    [Fact]
    public async Task Uklid_oznaci_visici_uploady_a_smaze_osirele_docasne_soubory()
    {
        var user = await app.CreateUserAsync(Unique("pcr"), Roles.Pcr);
        var c = await app.SeedCaseAsync(user, CaseStatus.Draft, AttachmentStatus.Uploading, AttachmentStatus.Uploading);
        var atts = await AttachmentsAsync(c.Id);
        var old = atts[0];
        var fresh = atts[1];
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Attachments.Where(a => a.Id == old.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTimeOffset.UtcNow.AddHours(-30)));
        });
        var tmp = Path.Combine(app.StorageRoot, "tmp");
        var oldTemp = Path.Combine(tmp, $"{old.Id:N}.part");
        var freshTemp = Path.Combine(tmp, $"{fresh.Id:N}.part");
        var orphan = Path.Combine(tmp, $"{Guid.NewGuid():N}.part");
        foreach (var f in new[] { oldTemp, freshTemp, orphan }) await File.WriteAllTextAsync(f, "x");
        File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddHours(-30));

        await app.WithScopeAsync(sp => UploadCleanupService.RunAsync(sp, interruptedBefore: null));

        atts = await AttachmentsAsync(c.Id);
        Assert.Equal(AttachmentStatus.Failed, atts.Single(a => a.Id == old.Id).Status);
        Assert.Equal(AttachmentStatus.Uploading, atts.Single(a => a.Id == fresh.Id).Status);
        Assert.False(File.Exists(oldTemp));
        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(freshTemp));

        // Po restartu aplikace se nedokončené uploady založené před startem označí jako přerušené.
        await app.WithScopeAsync(sp => UploadCleanupService.RunAsync(sp, interruptedBefore: DateTimeOffset.UtcNow));
        var f2 = (await AttachmentsAsync(c.Id)).Single(a => a.Id == fresh.Id);
        Assert.Equal(AttachmentStatus.Failed, f2.Status);
        Assert.Contains("restartem", f2.FailureReason);
        Assert.False(File.Exists(freshTemp));
    }

    /// <summary>Stream, který po určitém počtu bajtů selže jako přerušené spojení.</summary>
    private sealed class BreakingStream(byte[] data, int breakAfter) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position >= breakAfter) throw new IOException("Spojení přerušeno (test).");
            var max = (int)Math.Min(buffer.Length, breakAfter - Position);
            return await base.ReadAsync(buffer[..max], ct);
        }
    }
}

public class UploadLimitTests(SmallLimitsAppFactory app) : IClassFixture<SmallLimitsAppFactory>
{
    [Fact]
    public async Task Soubor_nad_limit_se_odmitne_pred_zapisem()
    {
        var user = await app.CreateUserAsync("limit.file", Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var res = await (await app.LoggedInAsync(user)).UploadAsync(c.Id, "velky.mp4", FakeVideo.Mp4(1024 * 1024 + 1));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, res.StatusCode);
        Assert.Empty(await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Attachments.Where(a => a.CaseId == c.Id).ToListAsync()));
    }

    [Fact]
    public async Task Soubezne_uploady_neprekroci_limit_pripadu()
    {
        var user = await app.CreateUserAsync("limit.case", Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var client = await app.LoggedInAsync(user);
        var size = 900 * 1024; // 3 × 0,88 MB > limit 2 MB → projdou nejvýše dva

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => client.UploadAsync(c.Id, $"soubeh{i}.mp4", FakeVideo.Mp4(size))));
        Assert.Equal(2, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.RequestEntityTooLarge));
        var stored = await app.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Attachments
            .Where(a => a.CaseId == c.Id && a.Status == AttachmentStatus.Complete).SumAsync(a => a.SizeBytes));
        Assert.True(stored <= 2 * 1024 * 1024);
    }
}

public class UploadNoSpaceTests(NoFreeSpaceAppFactory app) : IClassFixture<NoFreeSpaceAppFactory>
{
    [Fact]
    public async Task Nedostatek_mista_vrati_507()
    {
        var user = await app.CreateUserAsync("nospace.pcr", Roles.Pcr);
        var c = await app.SeedCaseAsync(user);
        var res = await (await app.LoggedInAsync(user)).UploadAsync(c.Id, "a.mp4", FakeVideo.Mp4());
        Assert.Equal((HttpStatusCode)507, res.StatusCode);
        Assert.Contains("volného místa", await res.Content.ReadAsStringAsync());
    }
}

public class VideoSignatureTests
{
    [Fact]
    public void Rozpozna_formaty()
    {
        Assert.Equal(VideoSignature.Kind.IsoBmff, VideoSignature.Detect(FakeVideo.Mp4(100)));
        Assert.Equal(VideoSignature.Kind.QuickTime, VideoSignature.Detect(FakeVideo.MovLegacy(100)));
        Assert.Equal(VideoSignature.Kind.Avi, VideoSignature.Detect(FakeVideo.Avi(100)));
        Assert.Equal(VideoSignature.Kind.Matroska, VideoSignature.Detect(FakeVideo.Mkv(100)));
        Assert.Equal(VideoSignature.Kind.Unknown, VideoSignature.Detect(FakeVideo.Exe(100)));
        Assert.Equal(VideoSignature.Kind.Unknown, VideoSignature.Detect(new byte[5]));
        Assert.Equal(VideoSignature.Kind.Dav, VideoSignature.Detect(FakeVideo.Dav(100)));
        Assert.Equal(VideoSignature.Kind.Dav, VideoSignature.Detect(FakeVideo.DavDahuaHeader(100)));
        Assert.Equal(VideoSignature.Kind.Unknown, VideoSignature.Detect("DHA"u8.ToArray()));
    }

    [Theory]
    [InlineData(".mp4", VideoSignature.Kind.QuickTime, null)]
    [InlineData(".avi", VideoSignature.Kind.Matroska, null)]
    [InlineData(".MKV", VideoSignature.Kind.Matroska, "video/x-matroska")]
    [InlineData(".dav", VideoSignature.Kind.Dav, "application/octet-stream")]
    [InlineData(".DAV", VideoSignature.Kind.Dav, "application/octet-stream")]
    [InlineData(".mp4", VideoSignature.Kind.Dav, null)]
    [InlineData(".dav", VideoSignature.Kind.IsoBmff, null)]
    public void Kontroluje_shodu_s_priponou(string ext, VideoSignature.Kind kind, string? expected) =>
        Assert.Equal(expected, VideoSignature.ContentTypeFor(ext, kind));

    [Theory]
    [InlineData("../../etc/passwd.mp4", "passwd.mp4")]
    [InlineData(@"C:\Users\pcr\Video\zaznam.mov", "zaznam.mov")]
    [InlineData("a\u0000b\u001F.mkv", "ab.mkv")]
    [InlineData("kamera\u202E4pm.exe.mp4", "kamera4pm.exe.mp4")]   // RLO: obrácený směr textu
    [InlineData("video\u200B\u2066\u2069\uFEFF.mov", "video.mov")]    // nulová šířka, izolace směru, BOM
    [InlineData("radek\u2028dva\u2029.avi", "radekdva.avi")]          // oddělovače řádků a odstavců
    [InlineData("Záznam – kamera č. 1.mp4", "Záznam – kamera č. 1.mp4")] // běžná diakritika a pomlčka zůstanou
    [InlineData("\u202E", null)]
    [InlineData("  ", null)]
    [InlineData("..", null)]
    [InlineData(null, null)]
    public void Nazev_souboru_se_ocisti(string? raw, string? expected) => Assert.Equal(expected, UploadService.SanitizeFileName(raw));
}
