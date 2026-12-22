using System.Text;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Net.Codecrete.QrCodeGenerator;
using Npgsql;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;
using PcrMmch.Web.Services.Handovers;
using UglyToad.PdfPig;

namespace PcrMmch.Tests;

/// <summary>Syntetická videa se skutečnou hlavičkou kontejneru (délka) a syntetický obrázek PNG.</summary>
public static class SyntheticMedia
{
    private static byte[] Box(string type, params byte[][] content)
    {
        var len = 8 + content.Sum(c => c.Length);
        var b = new byte[len];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)len);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        var o = 8;
        foreach (var c in content) { c.CopyTo(b, o); o += c.Length; }
        return b;
    }

    private static byte[] Mvhd(uint timescale, ulong duration, bool v1)
    {
        var b = new byte[v1 ? 112 : 100];
        b[0] = (byte)(v1 ? 1 : 0);
        if (v1)
        {
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), timescale);
            BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(24), duration);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(12), timescale);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), (uint)duration);
        }
        return b;
    }

    /// <summary>MP4: ftyp + moov/mvhd (+ mdat s náhodnými daty); moov případně až za mdat (časté u kamer).</summary>
    public static byte[] Mp4(double seconds, bool moovAtEnd = false, bool v1 = false, string brand = "isom", int payload = 150_000)
    {
        var ftyp = Box("ftyp", System.Text.Encoding.ASCII.GetBytes(brand), new byte[4], System.Text.Encoding.ASCII.GetBytes(brand));
        var moov = Box("moov", Box("mvhd", Mvhd(600, (ulong)Math.Round(seconds * 600), v1)), Box("trak", new byte[16]));
        var data = new byte[payload];
        Random.Shared.NextBytes(data);
        var mdat = Box("mdat", data);
        return moovAtEnd ? [.. ftyp, .. mdat, .. moov] : [.. ftyp, .. moov, .. mdat];
    }

    public static byte[] Avi(double seconds, int fps = 25)
    {
        static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
        static byte[] Chunk(string id, byte[] data) => [.. System.Text.Encoding.ASCII.GetBytes(id), .. U32((uint)data.Length), .. data];
        var avih = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(avih, (uint)(1_000_000 / fps));
        BinaryPrimitives.WriteUInt32LittleEndian(avih.AsSpan(16), (uint)(seconds * fps));
        var hdrl = Chunk("LIST", [.. "hdrl"u8, .. Chunk("avih", avih)]);
        var movi = new byte[100_000];
        Random.Shared.NextBytes(movi);
        var body = (byte[])[.. "AVI "u8, .. hdrl, .. Chunk("LIST", [.. "movi"u8, .. movi])];
        return [.. "RIFF"u8, .. U32((uint)body.Length), .. body];
    }

    /// <summary>Matroska: EBML hlavička, Segment s Info (TimecodeScale 1 ms, Duration jako float64 v ms).</summary>
    public static byte[] Mkv(double seconds, bool float32 = false)
    {
        static byte[] Size(long n) => n < 0x7F ? [(byte)(0x80 | n)] : [(byte)(0x40 | (n >> 8)), (byte)n];
        static byte[] El(byte[] id, byte[] data) => [.. id, .. Size(data.Length), .. data];
        var dur = new byte[float32 ? 4 : 8];
        if (float32) BinaryPrimitives.WriteSingleBigEndian(dur, (float)(seconds * 1000));
        else BinaryPrimitives.WriteDoubleBigEndian(dur, seconds * 1000);
        var ebml = El([0x1A, 0x45, 0xDF, 0xA3], El([0x42, 0x82], "matroska"u8.ToArray()));
        var info = El([0x15, 0x49, 0xA9, 0x66], [.. El([0x2A, 0xD7, 0xB1], [0x0F, 0x42, 0x40]), .. El([0x44, 0x89], dur)]);
        var cluster = new byte[60_000];
        Random.Shared.NextBytes(cluster);
        // Segment s neznámou velikostí (živý záznam) – Info je před clusterem.
        return [.. ebml, 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. info, .. El([0x1F, 0x43, 0xB6, 0x75], [0xE7, 0x81, 0x00]), .. cluster];
    }

    /// <summary>Syntetický PNG (jednobarevný obdélník) – žádný skutečný znak města.</summary>
    public static byte[] Png(int width, int height)
    {
        static uint Crc(ReadOnlySpan<byte> data)
        {
            var c = 0xFFFFFFFFu;
            foreach (var x in data)
            {
                c ^= x;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return ~c;
        }
        static byte[] Chunk(string type, byte[] data)
        {
            var b = new byte[12 + data.Length];
            BinaryPrimitives.WriteUInt32BigEndian(b, (uint)data.Length);
            System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
            data.CopyTo(b, 8);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8 + data.Length), Crc(b.AsSpan(4, 4 + data.Length)));
            return b;
        }
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8; ihdr[9] = 2; // 8 bitů, RGB
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++) { raw.WriteByte(0x21); raw.WriteByte(0x47); raw.WriteByte((byte)(0x71 + (x + y) % 40)); }
        }
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) raw.WriteTo(zs);
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("IHDR", ihdr), .. Chunk("IDAT", z.ToArray()), .. Chunk("IEND", [])];
    }
}

/// <summary>Protokol s logem (syntetický PNG) a veřejnou adresou pro QR odkaz.</summary>
public class ProtocolAppFactory : AppFactory
{
    public readonly string LogoPath = Path.Combine(Path.GetTempPath(), "pcrmmch-pdflogo-" + Guid.NewGuid().ToString("N") + ".png");

    public ProtocolAppFactory() => File.WriteAllBytes(LogoPath, SyntheticMedia.Png(90, 110));

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Branding:PdfLogoPath"] = LogoPath,
        ["Notifications:PublicBaseUrl"] = "https://pcr-mmch.example.invalid/",
    };

    protected override async Task AfterDropAsync()
    {
        File.Delete(LogoPath);
        await base.AfterDropAsync();
    }
}

public class VideoDurationTests
{
    private static double? Read(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), "pcrmmch-dur-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(path, content);
            return VideoDuration.TryRead(path);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Delka_z_hlavicky_MP4_MOV_AVI_MKV()
    {
        Assert.Equal(245, Read(SyntheticMedia.Mp4(245)));
        Assert.Equal(3723.5, Read(SyntheticMedia.Mp4(3723.5, moovAtEnd: true)));
        Assert.Equal(90, Read(SyntheticMedia.Mp4(90, v1: true)));
        Assert.Equal(12, Read(SyntheticMedia.Mp4(12, brand: "qt  ")));
        Assert.Equal(64, Read(SyntheticMedia.Avi(64)));
        Assert.Equal(125.25, Read(SyntheticMedia.Mkv(125.25)));
        Assert.Equal(30, Read(SyntheticMedia.Mkv(30, float32: true)));
    }

    [Fact]
    public void Neznama_nebo_poskozena_hlavicka_vrati_null()
    {
        Assert.Null(Read(FakeVideo.Mp4()));             // ftyp bez moov (náhodná data)
        Assert.Null(Read(FakeVideo.Avi()));
        Assert.Null(Read(FakeVideo.Mkv()));
        Assert.Null(Read(SyntheticMedia.Mp4(245)[..40])); // useknutý soubor
        Assert.Null(Read(SyntheticMedia.Mp4(0)));        // nulová délka
        Assert.Null(Read(SyntheticMedia.Mp4(VideoDuration.MaxSeconds + 10)));
        Assert.Null(Read([]));
    }
}

public class ProtocolFormatTests
{
    [Fact]
    public void Casove_pasmo_SEC_SELC_hash_po_8_a_delka()
    {
        Assert.Equal("SEČ", AppTime.ZoneAbbreviation(new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero)));
        Assert.Equal("SELČ", AppTime.ZoneAbbreviation(new DateTimeOffset(2026, 7, 15, 10, 0, 0, TimeSpan.Zero)));
        // Přechod na letní čas 29. 3. 2026 v 1:00 UTC.
        Assert.Equal("SEČ", AppTime.ZoneAbbreviation(new DateTimeOffset(2026, 3, 29, 0, 59, 0, TimeSpan.Zero)));
        Assert.Equal("SELČ", AppTime.ZoneAbbreviation(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero)));
        Assert.Equal("15. 7. 2026 · 12:00:05 SELČ", AppTime.FormatWithZone(new DateTimeOffset(2026, 7, 15, 10, 0, 5, TimeSpan.Zero)));

        var hash = new string('a', 32) + new string('b', 32);
        Assert.Equal("aaaaaaaa aaaaaaaa aaaaaaaa aaaaaaaa bbbbbbbb bbbbbbbb bbbbbbbb bbbbbbbb", AppTime.GroupHash(hash));

        Assert.Equal("4:05", AppTime.FormatDuration(245));
        Assert.Equal("1:02:03", AppTime.FormatDuration(3723));
        Assert.Equal(245, AppTime.ParseDuration("4:05"));
        Assert.Equal(3723, AppTime.ParseDuration("1:02:03"));
        Assert.Equal(90, AppTime.ParseDuration("90"));
        Assert.Null(AppTime.ParseDuration("4:65"));
        Assert.Null(AppTime.ParseDuration("abc"));
        Assert.Null(AppTime.ParseDuration("1:2:3:4"));

        // Místní čas z formuláře → UTC (v létě +2 h, v zimě +1 h).
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 8, 30, 0, TimeSpan.Zero), AppTime.ParseLocalInput("2026-07-01T10:30"));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero), AppTime.ParseLocalInput("2026-12-01T10:30"));
        Assert.Null(AppTime.ParseLocalInput("1. 7. 2026"));
    }

    [Fact]
    public void Snimek_schematu_1_se_cte_a_vykresli_bez_novych_casti()
    {
        // Snímek uložený verzí 0.6 (bez nových polí).
        const string v1 = """
            {"schema":1,"handoverNumber":"PRE-2026-000001","submittedAt":"2026-12-01T09:00:00+00:00",
             "sender":{"name":"Policie České republiky","shortName":"PČR"},"recipient":{"name":"Magistrát města Chomutova","shortName":"MMCH"},
             "submittedBy":{"id":"6d1c3f43-0000-4000-8000-000000000001","userName":"pcr.synt","fullName":"Syntetický Policista"},
             "case":{"id":"6d1c3f43-0000-4000-8000-000000000002","caseNumber":"KRPU-SYNT-1/2026","title":"Syntetický případ",
                     "offenderInfo":"Syntetická osoba","description":null,"shredYear":2031,"createdAt":"2026-11-30T09:00:00+00:00"},
             "attachments":[{"id":"6d1c3f43-0000-4000-8000-000000000003","originalFileName":"kamera.mp4","sizeBytes":1000,
                     "sha256":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","contentType":"video/mp4",
                     "uploadedAt":"2026-12-01T08:00:00+00:00"}]}
            """;
        var s = HandoverSnapshot.FromJson(v1);
        Assert.Equal(1, s.Schema);
        Assert.Null(s.Purpose);
        Assert.Null(s.SubmittedBy.Unit);
        Assert.Null(s.Attachments[0].DurationSeconds);

        var pdf = ProtocolPdf.Render(s, new BrandingOptions(), "test");
        using var doc = PdfDocument.Open(pdf);
        var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
        Assert.Contains("PRE-2026-000001", text);
        Assert.Contains("SEČ", text);
        Assert.DoesNotContain("Účel a právní základ", text);
        Assert.DoesNotContain("Útvar", text);
        Assert.DoesNotContain("délka", text);
        Assert.Contains("01234567 89abcdef", text);
    }
}

public class ProtocolV2Tests(ProtocolAppFactory app) : IClassFixture<ProtocolAppFactory>
{
    private static string Text(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return string.Join("\n", doc.GetPages().Select(p => p.Text));
    }

    private async Task<(AppUser User, HttpClient Client, Case Case)> PcrWithProfileAsync()
    {
        var user = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        await app.Db(db => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(x => x
            .SetProperty(u => u.Unit, "Syntetické obvodní oddělení")
            .SetProperty(u => u.ServiceNumber, "SYN-123456")
            .SetProperty(u => u.PhoneNumber, "+420 000 000 111")
            .SetProperty(u => u.Email, "policista@example.invalid")));
        var c = await app.SeedCaseAsync(user);
        return (user, await app.LoggedInAsync(user), c);
    }

    /// <summary>
    /// Snímek schématu 2 po sloučení feature/protokol-pdf a feature/druh-prestupku: obsahuje pole obou větví
    /// (profil předávajícího, účel, odkaz na detail, údaje o záznamech i druh přestupku), uložená a čitelná z JSON,
    /// a protokol je všechny vypíše.
    /// </summary>
    [Fact]
    public async Task Snimek_schematu_2_obsahuje_pole_protokolu_v2_i_druh_prestupku()
    {
        var (_, client, c) = await PcrWithProfileAsync();
        await app.Db(db => db.Cases.Where(x => x.Id == c.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.OffenseKind, OffenseKind.General)));
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera_obe.mp4", SyntheticMedia.Mp4(245))).StatusCode);
        var att = await app.Db(db => db.Attachments.AsNoTracking().SingleAsync(a => a.CaseId == c.Id));
        var videos = $"/Pcr/Cases/{c.Id}/Videos";
        await client.PostFormAsync($"{videos}?handler=Details&attachmentId={att.Id}",
            new() { ["recordedAt"] = "2026-07-01T10:30", ["source"] = "Syntetická kamera C", ["note"] = "Syntetická poznámka C" }, tokenFrom: videos);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);

        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        var json = System.Text.Json.Nodes.JsonNode.Parse(h.SnapshotJson)!;
        Assert.Equal(HandoverSnapshot.CurrentSchema, (int)json["schema"]!);
        Assert.NotNull(json["case"]!["offenderSurname"]);                                          // schéma 3 (0.10.0)
        Assert.NotNull(json["case"]!["shredDate"]);
        Assert.Equal("General", (string)json["case"]!["offenseKind"]!);                         // druh přestupku
        Assert.Equal("Syntetické obvodní oddělení", (string)json["submittedBy"]!["unit"]!);      // protokol v2
        Assert.Equal("SYN-123456", (string)json["submittedBy"]!["serviceNumber"]!);
        Assert.NotNull(json["purpose"]);
        Assert.Equal($"https://pcr-mmch.example.invalid/p/{h.Number}", (string)json["detailUrl"]!);   // krátký odkaz pro QR (0.9.1)
        var a = json["attachments"]![0]!;
        Assert.Equal(245d, (double)a["durationSeconds"]!);
        Assert.Equal("Syntetická kamera C", (string)a["recordingSource"]!);
        Assert.Equal("Syntetická poznámka C", (string)a["note"]!);
        Assert.NotNull(a["recordedAt"]);

        // Čtení přes typ snímku zachová všechna pole.
        var snap = HandoverSnapshot.FromJson(h.SnapshotJson);
        Assert.Equal(OffenseKind.General, snap.Case.OffenseKind);
        Assert.Equal("+420 000 000 111", snap.SubmittedBy.Phone);
        Assert.Equal(ProtocolOptions.DefaultPurpose, snap.Purpose);
        Assert.Equal("Syntetická poznámka C", snap.Attachments.Single().Note);

        using var doc = PdfDocument.Open(await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey)));
        var text = string.Concat(doc.GetPages().Select(p => p.Text));
        Assert.Contains(Pdf.Flat("Druh přestupkuObecný a ostatní"), Pdf.Flat(text));
        Assert.Contains("Syntetické obvodní oddělení", text);
        Assert.Contains("Syntetická kamera C", text);

        // Snímek schématu 1 (bez obou sad polí) se dál čte: druh = null (Neurčeno), profil prázdný.
        var v1 = HandoverSnapshot.FromJson(h.SnapshotJson
            .Replace("\"schema\": 2", "\"schema\": 1").Replace("\"offenseKind\": \"General\"", "\"offenseKind\": null"));
        Assert.Null(v1.Case.OffenseKind);
    }

    [Fact]
    public async Task Protokol_v2_obsahuje_hlavicku_logo_QR_predavajiciho_ucel_udaje_o_zaznamech_a_misto_pro_pecet()
    {
        var (user, client, c) = await PcrWithProfileAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera_hlavicka.mp4", SyntheticMedia.Mp4(245))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera_bez_delky.mp4", FakeVideo.Mp4(120_000))).StatusCode);
        var atts = await app.Db(db => db.Attachments.AsNoTracking().Where(a => a.CaseId == c.Id).ToListAsync());
        var auto = atts.Single(a => a.OriginalFileName == "kamera_hlavicka.mp4");
        var manual = atts.Single(a => a.OriginalFileName == "kamera_bez_delky.mp4");
        Assert.Equal(245, auto.DurationSeconds);
        Assert.False(auto.DurationManual);
        Assert.Null(manual.DurationSeconds);

        // Krok 2 průvodce: volitelné údaje o záznamu; ruční délka jen tam, kde ji nešlo zjistit.
        var videos = $"/Pcr/Cases/{c.Id}/Videos";
        Assert.Contains("Údaje o záznamu (volitelné)", await client.GetStringAsync(videos));
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostFormAsync($"{videos}?handler=Details&attachmentId={manual.Id}", new()
        {
            ["recordedAt"] = "2026-07-01T10:30", ["source"] = "Syntetická kamera, křižovatka A", ["note"] = "Syntetická poznámka", ["duration"] = "1:02:03",
        }, tokenFrom: videos)).StatusCode);
        await client.PostFormAsync($"{videos}?handler=Details&attachmentId={auto.Id}", new() { ["duration"] = "9:99:99", ["source"] = "x" }, tokenFrom: videos);
        await client.PostFormAsync($"{videos}?handler=Details&attachmentId={auto.Id}", new() { ["duration"] = "0:10", ["source"] = "Kamera B" }, tokenFrom: videos);
        atts = await app.Db(db => db.Attachments.AsNoTracking().Where(a => a.CaseId == c.Id).ToListAsync());
        manual = atts.Single(a => a.Id == manual.Id);
        auto = atts.Single(a => a.Id == auto.Id);
        Assert.Equal(3723, manual.DurationSeconds);
        Assert.True(manual.DurationManual);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 8, 30, 0, TimeSpan.Zero), manual.RecordedAt);
        Assert.Equal("Syntetická kamera, křižovatka A", manual.RecordingSource);
        Assert.Equal(245, auto.DurationSeconds);   // automaticky zjištěnou délku nelze přepsat
        Assert.Equal("Kamera B", auto.RecordingSource); // neplatná délka (9:99:99) neuložila nic
        var details = (await app.AuditForCaseAsync(c.Id)).Where(a => a.Action == AuditService.Actions.AttachmentDetailsUpdated).ToList();
        Assert.Equal(2, details.Count);
        Assert.All(details, a => Assert.DoesNotContain("Syntetick", a.Detail));
        Assert.Contains("1:02:03 (ručně)", await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Review"));

        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));

        // Snímek schématu 3.
        var snap = HandoverSnapshot.FromJson(h.SnapshotJson);
        Assert.Equal(HandoverSnapshot.CurrentSchema, snap.Schema);
        Assert.Equal("Syntetické obvodní oddělení", snap.SubmittedBy.Unit);
        Assert.Equal("SYN-123456", snap.SubmittedBy.ServiceNumber);
        Assert.Equal("+420 000 000 111", snap.SubmittedBy.Phone);
        Assert.Equal("policista@example.invalid", snap.SubmittedBy.Email);
        Assert.Equal(ProtocolOptions.DefaultPurpose, snap.Purpose);
        Assert.Equal($"https://pcr-mmch.example.invalid/p/{h.Number}", snap.DetailUrl);
        var sm = snap.Attachments.Single(a => a.Id == manual.Id);
        Assert.Equal((3723d, true, "Syntetická poznámka"), (sm.DurationSeconds!.Value, sm.DurationManual, sm.Note!));

        // Po odeslání se údaje o záznamu měnit nedají.
        var late = await client.PostFormAsync($"{videos}?handler=Details&attachmentId={manual.Id}", new() { ["note"] = "pozdě" }, tokenFrom: $"/Pcr/Cases/{c.Id}");
        Assert.NotEqual(HttpStatusCode.OK, late.StatusCode);
        Assert.Equal("Syntetická poznámka", (await app.Db(db => db.Attachments.AsNoTracking().SingleAsync(a => a.Id == manual.Id))).Note);

        var pdf = await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey));
        using var doc = PdfDocument.Open(pdf);
        var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
        Assert.Contains(Pdf.Flat("Policie ČR → Magistrát města Chomutova"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("Účel a právní základ"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("zákona č. 250/2016 Sb."), Pdf.Flat(text));
        foreach (var v in new[] { "Syntetické obvodní oddělení", "SYN-123456", "+420 000 000 111", "policista@example.invalid" })
            Assert.Contains(Pdf.Flat(v), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat($"Odesláno{AppTime.FormatWithZone(h.SubmittedAt)}"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("4:05"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("1:02:03 (ručně)"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("1. 7. 2026"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("10:30 SELČ"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("Zdroj: Syntetická kamera, křižovatka A"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("Poznámka: Syntetická poznámka"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat(AppTime.GroupHash(auto.Sha256)), Pdf.Flat(text));
        Assert.Equal(doc.NumberOfPages > 1, Pdf.Flat(text).Contains(Pdf.Flat("Počet stran")));   // počet stran se neomezuje
        Assert.Contains(Pdf.Flat("Přílohy2 videozáznamy"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat(ProtocolPdf.SealLabel), Pdf.Flat(text));

        // Logo (syntetický PNG) na první straně a QR kód s krátkým odkazem na poslední straně (přečtený z vykresleného PDF).
        var page1 = doc.GetPage(1);
        Assert.Single(page1.GetImages());
        Assert.Equal(snap.DetailUrl, QrReadabilityTests.Decode(pdf)?.Text);
    }

    [Fact]
    public async Task Prevzeti_nevytvori_PDF_potvrzeni_jen_zapis_v_detailu_historii_a_auditu()
    {
        var (_, pcr, c) = await PcrWithProfileAsync();
        Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(60))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
        var mmchUser = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        var mmch = await app.LoggedInAsync(mmchUser);
        var detail = $"/Mmch/Cases/{c.Id}";

        var res = await mmch.PostFormAsync($"{detail}?handler=Receive", new() { ["ReceiveEspis"] = "ESPIS-SYNT-0042" }, tokenFrom: detail);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        var saved = await app.Db(db => db.Cases.Include(x => x.Offenders).Include(x => x.MmchInfo).AsNoTracking().SingleAsync(x => x.Id == c.Id));
        Assert.Equal(CaseStatus.Received, saved.Status);
        Assert.Equal(mmchUser.Id, saved.ReceivedById);
        Assert.Equal("ESPIS-SYNT-0042", saved.MmchInfo!.EspisNumber);
        Assert.Null(h.ReceiptStorageKey);
        Assert.Null(h.ReceiptSha256);
        Assert.Null(h.ReceiptCreatedAt);
        Assert.Empty(Directory.Exists(Path.Combine(app.StorageRoot, "receipts"))
            ? Directory.GetFiles(Path.Combine(app.StorageRoot, "receipts"), $"{h.Id:N}*") : []);

        var audit = await app.AuditForCaseAsync(c.Id);
        Assert.Single(audit, a => a.Action == AuditService.Actions.CaseReceived && a.UserId == mmchUser.Id);
        Assert.DoesNotContain(audit, a => a.Action == AuditService.Actions.ReceiptCreated);

        // Žádná tlačítka ani odkazy na potvrzení; převzetí je vidět v detailu a historii.
        var html = await mmch.GetStringAsync(detail);
        Assert.DoesNotContain("handler=Receipt", html);
        Assert.DoesNotContain("Potvrzení o převzetí", html);
        Assert.Contains(mmchUser.FullName, html);
        var history = await mmch.GetStringAsync($"{detail}?tab=historie");
        Assert.Contains("Převzato pracovníkem MMCH", history);
        Assert.DoesNotContain("handler=Receipt", history);
        Assert.DoesNotContain("receipt-link", await pcr.GetStringAsync($"/Pcr/Cases/{c.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await mmch.GetAsync($"{detail}?handler=Receipt")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pcr.GetAsync($"/Pcr/Cases/{c.Id}?handler=Receipt")).StatusCode);
    }

    /// <summary>Potvrzení vytvořená do verze 0.9.x zůstávají stažitelná v historii (MMCH) a v historii dokumentů (PČR).</summary>
    [Fact]
    public async Task Starsi_potvrzeni_o_prevzeti_zustava_ke_stazeni_v_historii()
    {
        var (_, pcr, c) = await PcrWithProfileAsync();
        Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(60))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch));
        var detail = $"/Mmch/Cases/{c.Id}";
        await mmch.PostFormAsync($"{detail}?handler=Receive", new(), tokenFrom: detail);
        var (path, pdf) = await app.SeedLegacyReceiptAsync(c.Id);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));

        // Hlavní záložka bez tlačítka, odkaz jen v historii.
        Assert.DoesNotContain("handler=Receipt", await mmch.GetStringAsync(detail));
        var history = await mmch.GetStringAsync($"{detail}?tab=historie");
        Assert.Contains("Potvrzení o převzetí (PDF)", history);
        Assert.Contains($"/Mmch/Cases/{c.Id}?handler=Receipt", history);
        Assert.Contains("receipt-link", await pcr.GetStringAsync($"/Pcr/Cases/{c.Id}"));
        foreach (var (client, url) in new[] { (mmch, $"{detail}?handler=Receipt"), (pcr, $"/Pcr/Cases/{c.Id}?handler=Receipt") })
        {
            var dl = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
            Assert.Equal("application/pdf", dl.Content.Headers.ContentType!.MediaType);
            Assert.Equal(pdf, await dl.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(2, (await app.AuditForCaseAsync(c.Id)).Count(a => a.Action == AuditService.Actions.ReceiptDownloaded));

        // Cizí PČR, admin a nepřihlášený potvrzení nestáhnou.
        var other = await app.LoggedInAsync(await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/Pcr/Cases/{c.Id}?handler=Receipt")).StatusCode);
        var (_, admin) = await app.AdminAsync();
        foreach (var url in new[] { $"{detail}?handler=Receipt", $"/Pcr/Cases/{c.Id}?handler=Receipt" })
        {
            Assert.NotEqual(HttpStatusCode.OK, (await admin.GetAsync(url)).StatusCode);
            Assert.NotEqual(HttpStatusCode.OK, (await app.CreateBrowser().GetAsync(url)).StatusCode);
        }

        // Změněný soubor se nevydá (ověření SHA-256).
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.AppendAllTextAsync(path, "x");
        Assert.Equal(HttpStatusCode.InternalServerError, (await mmch.GetAsync($"{detail}?handler=Receipt")).StatusCode);

        // Otisk potvrzení nelze v databázi změnit (trigger).
        await using var conn = new NpgsqlConnection(app.Db.ConnectionString);
        await conn.OpenAsync();
        foreach (var sql in new[]
                 {
                     $"update handovers set receipt_sha256 = 'x' where case_id = '{c.Id}'",
                     $"update handovers set receipt_sha256 = null where case_id = '{c.Id}'",
                     $"update handovers set receipt_created_at = now() where case_id = '{c.Id}'",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        }
    }

    [Fact]
    public async Task Ulozeny_protokol_starsi_verze_se_pri_stazeni_nepregeneruje()
    {
        var (_, pcr, c) = await PcrWithProfileAsync();
        Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(5))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));

        // Stahuje se přesně soubor uložený při odeslání (i když ho dnešní verze sází jinak) – nikdy se nesází znovu.
        var path = Path.Combine(app.StorageRoot, h.ProtocolStorageKey);
        var stored = await File.ReadAllBytesAsync(path);
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch));
        Assert.Equal(stored, await mmch.GetByteArrayAsync($"/Mmch/Cases/{c.Id}?handler=Protocol"));
        Assert.Equal(stored, await pcr.GetByteArrayAsync($"/Pcr/Cases/{c.Id}?handler=Protocol"));
        var rerendered = ProtocolPdf.Render(HandoverSnapshot.FromJson(h.SnapshotJson), new BrandingOptions(), "verze 9.9.9");
        Assert.NotEqual(stored, rerendered);

        // Poškozený nebo podvržený soubor se odmítne (kontrola SHA-256), náhradní protokol se nevygeneruje.
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, mode | UnixFileMode.UserWrite);
        await File.WriteAllBytesAsync(path, rerendered);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await mmch.GetAsync($"/Mmch/Cases/{c.Id}?handler=Protocol")).StatusCode);
            Assert.Equal(rerendered, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            await File.WriteAllBytesAsync(path, stored);
            File.SetUnixFileMode(path, mode);
        }
    }

    [Fact]
    public async Task Prevzeti_bez_eSPIS_projde_a_prilis_dlouhe_eSPIS_odmitne()
    {
        var (_, pcr, c) = await PcrWithProfileAsync();
        Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(5))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch));
        var detail = $"/Mmch/Cases/{c.Id}";

        await mmch.PostFormAsync($"{detail}?handler=Receive", new() { ["ReceiveEspis"] = new string('9', MmchCaseService.EspisMaxLength + 1) }, tokenFrom: detail);
        Assert.Equal(CaseStatus.Submitted, (await app.GetCaseAsync(c.Id))!.Status);

        await mmch.PostFormAsync($"{detail}?handler=Receive", new(), tokenFrom: detail);
        Assert.Equal(CaseStatus.Received, (await app.GetCaseAsync(c.Id))!.Status);
        Assert.Null(await app.Db(db => db.MmchCaseInfos.AsNoTracking().Where(i => i.CaseId == c.Id).Select(i => i.EspisNumber).FirstOrDefaultAsync()));
    }

    [Fact]
    public async Task Admin_vyplni_profil_predavajiciho_audit_bez_hodnot()
    {
        var (_, admin) = await app.AdminAsync();
        var unitA = await app.CreateUnitAsync("Syntetický útvar " + Guid.NewGuid().ToString("N")[..6]);
        var unitB = await app.CreateUnitAsync("Jiný syntetický útvar " + Guid.NewGuid().ToString("N")[..6]);
        var name = $"pcr.{Guid.NewGuid():N}"[..20];
        var res = await admin.PostFormAsync("/Admin/Users/New", new()
        {
            ["UserName"] = name, ["Input.FullName"] = "Syntetický Nový", ["Input.Role"] = Roles.Pcr,
            ["Input.UnitId"] = unitA.Id.ToString(), ["Input.ServiceNumber"] = "SYN-1", ["Input.Phone"] = "+420 111 222 333",
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var u = await app.Db(db => db.Users.AsNoTracking().SingleAsync(x => x.UserName == name));
        Assert.Equal((unitA.Name, unitA.Id, "SYN-1", "+420 111 222 333"), (u.Unit!, u.UnitId!.Value, u.ServiceNumber!, u.PhoneNumber!));

        var edit = $"/Admin/Users/{u.Id}";
        Assert.Contains("Profil předávajícího", await admin.GetStringAsync(edit));
        await admin.PostFormAsync(edit, new()
        {
            ["Input.FullName"] = "Syntetický Nový", ["Input.Role"] = Roles.Pcr, ["IsActive"] = "true",
            ["Input.UnitId"] = unitB.Id.ToString(), ["Input.ServiceNumber"] = "", ["Input.Phone"] = "+420 111 222 333",
        });
        u = await app.Db(db => db.Users.AsNoTracking().SingleAsync(x => x.UserName == name));
        Assert.Equal(unitB.Name, u.Unit);
        Assert.Null(u.ServiceNumber);
        var ev = await app.Db(db => db.AuditEvents.AsNoTracking()
            .Where(a => a.Action == AuditService.Actions.UserUpdated && a.Target == name).OrderBy(a => a.Id).ToListAsync());
        Assert.Contains(ev, a => a.Detail!.Contains("útvar") && a.Detail.Contains("služební číslo"));
        Assert.All(ev, a => Assert.DoesNotContain("SYN-1", a.Detail));
        // Změna útvaru mění viditelnost případů – vlastní audit s názvy útvarů.
        Assert.True(await app.Db(db => db.AuditEvents.AnyAsync(a => a.Action == AuditService.Actions.UserUnitChanged && a.Target == name
            && a.Detail!.Contains(unitA.Name) && a.Detail.Contains(unitB.Name))));

        // Neplatný telefon se neuloží.
        await admin.PostFormAsync(edit, new()
        {
            ["Input.FullName"] = "Syntetický Nový", ["Input.Role"] = Roles.Pcr, ["IsActive"] = "true", ["Input.Phone"] = "<script>",
        });
        Assert.Equal("+420 111 222 333", (await app.Db(db => db.Users.AsNoTracking().SingleAsync(x => x.UserName == name))).PhoneNumber);
    }
}

public static class LegacyReceipts
{
    /// <summary>
    /// Potvrzení o převzetí tak, jak ho vytvářela verze 0.9.x: syntetické PDF v receipts/ (jen pro čtení) a otisk v předání.
    /// </summary>
    public static async Task<(string Path, byte[] Pdf)> SeedLegacyReceiptAsync(this AppFactory app, Guid caseId)
    {
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == caseId));
        var pdf = Encoding.ASCII.GetBytes($"%PDF-1.7\n% Potvrzení o převzetí {h.Number} (syntetické, verze 0.9.x)\n%%EOF\n");
        var key = $"receipts/{h.Id:N}.pdf";
        var path = Path.Combine(app.StorageRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, pdf);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        var sha = Convert.ToHexStringLower(SHA256.HashData(pdf));
        await app.Db(db => db.Handovers.Where(x => x.Id == h.Id).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.ReceiptStorageKey, key).SetProperty(p => p.ReceiptSha256, sha)
            .SetProperty(p => p.ReceiptCreatedAt, DateTimeOffset.UtcNow.AddDays(-1))));
        return (path, pdf);
    }
}

public class ReceiptPurgeTests(ShredAppFactory app) : IClassFixture<ShredAppFactory>
{
    [Fact]
    public async Task Skartace_smaze_i_potvrzeni_o_prevzeti()
    {
        var c = await app.SubmittedCaseAsync(received: false);
        var mmch = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        Assert.Equal(MmchResult.Ok, await app.WithScopeAsync(sp => sp.GetRequiredService<MmchCaseService>()
            .ReceiveAsync(UploadClient.Principal(mmch, Roles.Mmch), c.Id, "ESPIS-P")));
        // Starší potvrzení (do 0.9.x) – skartace ho smaže spolu s případem.
        var (receipt, _) = await app.SeedLegacyReceiptAsync(c.Id);
        Assert.True(File.Exists(receipt));

        await app.WithScopeAsync(sp => sp.GetRequiredService<PcrMmch.Web.Services.Admin.ShredJob>().RunAsync());
        Assert.False(File.Exists(receipt));
        Assert.False(await app.Db(db => db.Handovers.AnyAsync(x => x.CaseId == c.Id)));
    }
}
