using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;
using PcrMmch.Web.Services.Antivirus;
using PcrMmch.Web.Services.Handovers;
using UglyToad.PdfPig;

namespace PcrMmch.Tests;

/// <summary>Syntetické archivy ZIP pro testy (žádná skutečná data). EICAR se skládá až za běhu (CliCommands.EicarSample).</summary>
public static class TestZip
{
    public static byte[] Make(params (string Name, byte[] Data)[] entries) => Make(CompressionLevel.Optimal, entries);

    public static byte[] Make(CompressionLevel level, params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                using var s = zip.CreateEntry(name, level).Open();
                s.Write(data);
            }
        return ms.ToArray();
    }

    public static byte[] Clean() => Make(("popis.txt", "Syntetický popis záznamu.\n"u8.ToArray()), ("snimek.bin", RandomNumberGenerator.GetBytes(4096)));

    /// <summary>EICAR bez komprese (falešný clamd hledá vzorek v surových datech; skutečný clamd archiv rozbalí).</summary>
    public static byte[] Eicar(CompressionLevel level = CompressionLevel.NoCompression) =>
        Make(level, ("eicar.com", CliCommands.EicarSample()), ("popis.txt", "Syntetický test.\n"u8.ToArray()));

    /// <summary>Malý archiv, který se rozbalí na <paramref name="megabytes"/> MB nul (ZIP bomba v malém).</summary>
    public static byte[] Bomb(int megabytes) => Make(("nuly.bin", new byte[megabytes * 1024 * 1024]));

    public static byte[] ManyFiles(int count) =>
        Make(Enumerable.Range(1, count).Select(i => ($"soubor_{i:D5}.txt", Encoding.ASCII.GetBytes($"radek {i}\n"))).ToArray());

    public static byte[] Nested(int depth)
    {
        var inner = Make(("dno.txt", "Syntetické dno.\n"u8.ToArray()));
        for (var i = 1; i < depth; i++) inner = Make(($"uroven_{i}.zip", inner));
        return inner;
    }

    /// <summary>Hlavička ZIP (PK\x03\x04), dál nesmysl – poškozený archiv.</summary>
    public static byte[] Corrupt()
    {
        var b = RandomNumberGenerator.GetBytes(8192);
        "PK\x03\x04"u8.ToArray().CopyTo(b, 0);
        return b;
    }

    /// <summary>Archiv šifrovaný klasickým ZipCrypto (heslo „heslo“), stored – .NET umí jen poznat, že je šifrovaný.</summary>
    public static byte[] Encrypted()
    {
        var name = "tajne.txt"u8.ToArray();
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Synteticky obsah\n", 50)));
        var crc = ~data.Aggregate(0xFFFFFFFFu, (c, b) => Crc1(c, b));
        var keys = new uint[] { 0x12345678, 0x23456789, 0x34567890 };
        void Update(byte b)
        {
            keys[0] = Crc1(keys[0], b);
            keys[1] = unchecked((keys[1] + (keys[0] & 0xff)) * 134775813 + 1);
            keys[2] = Crc1(keys[2], (byte)(keys[1] >> 24));
        }
        foreach (var ch in "heslo"u8) Update(ch);
        var plain = RandomNumberGenerator.GetBytes(11).Append((byte)(crc >> 24)).Concat(data).ToArray();
        var enc = new byte[plain.Length];
        for (var i = 0; i < plain.Length; i++)
        {
            var t = (ushort)(keys[2] | 2);
            enc[i] = (byte)(plain[i] ^ (byte)((t * (t ^ 1)) >> 8));
            Update(plain[i]);
        }

        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)1); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0);
        w.Write(crc); w.Write(enc.Length); w.Write(data.Length); w.Write((ushort)name.Length); w.Write((ushort)0); w.Write(name); w.Write(enc);
        var cdOffset = (int)ms.Position;
        w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write((ushort)1); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0);
        w.Write(crc); w.Write(enc.Length); w.Write(data.Length); w.Write((ushort)name.Length); w.Write((ushort)0); w.Write((ushort)0);
        w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write(0u); w.Write(name);
        var cdSize = (int)ms.Position - cdOffset;
        w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)1); w.Write(cdSize); w.Write(cdOffset); w.Write((ushort)0);
        w.Flush();
        return ms.ToArray();
    }

    private static uint Crc1(uint c, byte b)
    {
        var x = (c ^ b) & 0xff;
        for (var k = 0; k < 8; k++) x = (x & 1) != 0 ? 0xEDB88320 ^ (x >> 1) : x >> 1;
        return x ^ (c >> 8);
    }
}

/// <summary>
/// Falešný clamd na loopbacku (protokol INSTREAM): EICAR v surových datech = nález, jinak OK.
/// Refuse = spojení hned zavře (clamd spadl), Hang = na INSTREAM nikdy neodpoví (časový limit).
/// </summary>
public sealed class FakeClamd : IDisposable
{
    public enum Behavior { Normal, Refuse, Hang }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private int _scans;
    public Behavior Mode { get; set; } = Behavior.Normal;
    public int Port { get; }
    public int Scans => Volatile.Read(ref _scans);
    public const string VersionReply = "ClamAV 1.5.5/28215/Fri Dec 18 08:00:00 2026";

    public FakeClamd()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = HandleAsync(c);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            if (Mode == Behavior.Refuse) return;
            var s = client.GetStream();
            var cmd = new List<byte>();
            var one = new byte[1];
            while (await s.ReadAsync(one, _cts.Token) == 1 && one[0] != 0) cmd.Add(one[0]);
            switch (Encoding.ASCII.GetString(cmd.ToArray()))
            {
                case "zPING": await s.WriteAsync("PONG\0"u8.ToArray(), _cts.Token); break;
                case "zVERSION": await s.WriteAsync(Encoding.ASCII.GetBytes(VersionReply + "\0"), _cts.Token); break;
                case "zINSTREAM":
                    var data = new MemoryStream();
                    var len = new byte[4];
                    while (true)
                    {
                        await s.ReadExactlyAsync(len, _cts.Token);
                        var n = (int)BinaryPrimitives.ReadUInt32BigEndian(len);
                        if (n == 0) break;
                        var chunk = new byte[n];
                        await s.ReadExactlyAsync(chunk, _cts.Token);
                        data.Write(chunk);
                    }
                    if (Mode == Behavior.Hang) { await Task.Delay(Timeout.Infinite, _cts.Token); return; }
                    Interlocked.Increment(ref _scans);
                    var found = data.ToArray().AsSpan().IndexOf("EICAR-STANDARD-ANTIVIRUS-TEST-FILE"u8) >= 0;
                    await s.WriteAsync(Encoding.ASCII.GetBytes(found ? "stream: Eicar-Test-Signature FOUND\0" : "stream: OK\0"), _cts.Token);
                    break;
            }
        }
        catch { /* spojení ukončené klientem */ }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}

/// <summary>Aplikace se zapnutým antivirem proti falešnému clamd; pracovník na pozadí neběží (kontrola se volá přímo).</summary>
public class AntivirusAppFactory : AppFactory
{
    public FakeClamd Clamd { get; } = new();

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Antivirus:Enabled"] = "true",
        ["Antivirus:Host"] = "127.0.0.1",
        ["Antivirus:Port"] = Clamd.Port.ToString(),
        ["Antivirus:BackgroundWorker"] = "false",
        ["Antivirus:TimeoutSeconds"] = "2",
        ["Antivirus:ConnectTimeoutSeconds"] = "2",
        ["Antivirus:MaxTimeouts"] = "2",
        ["Antivirus:ZipMaxUncompressedMb"] = "2",
        ["Antivirus:ZipMaxEntries"] = "50",
        ["Antivirus:ZipMaxDepth"] = "3",
        ["Notifications:SecurityRecipients:0"] = "bezpecnost@example.invalid",
    };

    protected override Task AfterDropAsync()
    {
        Clamd.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>Kontrola archivu v aplikaci (doplňuje clamd: ten ZIP64 bombu ani poškozený archiv neodhalil).</summary>
public class ZipInspectorTests
{
    private static async Task<string?> InspectAsync(byte[] zip, long maxBytes = 2 * 1024 * 1024, int maxEntries = 50, int maxDepth = 3)
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcrmmch-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "a.zip");
            await File.WriteAllBytesAsync(path, zip);
            return await new ZipInspector(maxBytes, maxEntries, maxDepth, dir).InspectAsync(path, CancellationToken.None);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Bezny_archiv_vcetne_vnoreneho_projde() =>
        Assert.Null(await InspectAsync(TestZip.Make(("a.txt", "A"u8.ToArray()), ("vnoreny.zip", TestZip.Clean())), maxDepth: 3));

    [Fact]
    public async Task Sifrovany_archiv_je_podezrely()
    {
        Assert.Equal(ZipInspector.Encrypted, await InspectAsync(TestZip.Encrypted()));
        Assert.Contains("šifrovaný", ZipInspector.Describe(ZipInspector.Encrypted));
    }

    [Fact]
    public async Task ZIP_bomba_se_pozna_podle_skutecne_rozbalenych_dat() =>
        Assert.Equal(ZipInspector.Bomb, await InspectAsync(TestZip.Bomb(3)));

    [Fact]
    public async Task Prilis_mnoho_souboru_a_hluboke_vnoreni()
    {
        Assert.Equal(ZipInspector.TooManyFiles, await InspectAsync(TestZip.ManyFiles(60)));
        Assert.Null(await InspectAsync(TestZip.Nested(3)));
        Assert.Equal(ZipInspector.TooDeep, await InspectAsync(TestZip.Nested(5)));
    }

    [Fact]
    public async Task Poskozeny_a_prazdny_archiv_je_necitelny()
    {
        Assert.Equal(ZipInspector.Unreadable, await InspectAsync(TestZip.Corrupt()));
        Assert.Equal(ZipInspector.Unreadable, await InspectAsync(TestZip.Make()));
    }

    [Theory]
    [InlineData("stream: OK", ClamdVerdict.Clean, null)]
    [InlineData("stream: Eicar-Test-Signature FOUND", ClamdVerdict.Found, "Eicar-Test-Signature")]
    [InlineData("stream: Heuristics.Encrypted.Zip FOUND", ClamdVerdict.Found, "Heuristics.Encrypted.Zip")]
    [InlineData("INSTREAM size limit exceeded. ERROR", ClamdVerdict.Error, "INSTREAM size limit exceeded.")]
    public void Odpoved_clamd_se_spravne_vyklada(string reply, ClamdVerdict verdict, string? detail)
    {
        var r = ClamdClient.ParseScanReply(reply);
        Assert.Equal(verdict, r.Verdict);
        Assert.Equal(detail, r.Detail);
    }

    [Fact]
    public void Verze_clamd_obsahuje_cislo_a_datum_databaze()
    {
        var v = ClamdVersion.Parse(FakeClamd.VersionReply);
        Assert.Equal("ClamAV 1.5.5", v.Engine);
        Assert.Equal(28215, v.DatabaseVersion);
        Assert.Equal(new DateTime(2026, 12, 18), v.DatabaseDate!.Value.UtcDateTime.Date);
        Assert.Equal("ClamAV 1.5.5/28215", v.Short);
    }
}

public class AntivirusTests(AntivirusAppFactory app) : IClassFixture<AntivirusAppFactory>
{
    private Task<ScanBatchOutcome> ScanAsync() =>
        app.WithScopeAsync(sp => sp.GetRequiredService<AntivirusScanner>().ProcessPendingAsync());

    private Task<Attachment> AttachmentAsync(Guid caseId, string name) =>
        app.Db(db => db.Attachments.AsNoTracking().SingleAsync(a => a.CaseId == caseId && a.OriginalFileName == name));

    private async Task<(AppUser User, HttpClient Client, Case Case)> DraftAsync()
    {
        var user = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        return (user, await app.LoggedInAsync(user), await app.SeedCaseAsync(user));
    }

    private async Task<HttpClient> MmchAsync() =>
        await app.LoggedInAsync(await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch));

    /// <summary>Každý test začíná s prázdnou frontou a funkčním clamd.</summary>
    private async Task CleanQueueAsync()
    {
        app.Clamd.Mode = FakeClamd.Behavior.Normal;
        await ScanAsync();
    }

    [Fact]
    public async Task Soubor_jde_odeslat_az_po_kontrole_s_vysledkem_Cisty()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4())).StatusCode);
        Assert.Equal(ScanStatus.Pending, (await AttachmentAsync(c.Id, "kamera.mp4")).ScanStatus);

        var blocked = await client.SubmitAsync(c.Id);
        Assert.Contains("se ještě kontroluje antivirem", await blocked.Content.ReadAsStringAsync());
        Assert.Contains("Kontroluje se", await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos"));

        Assert.Contains("data-scan-pending", await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos"));
        Assert.Equal(ScanBatchOutcome.Worked, await ScanAsync());
        var a = await AttachmentAsync(c.Id, "kamera.mp4");
        Assert.Equal(ScanStatus.Clean, a.ScanStatus);
        // Po kontrole se stránka přestane sama obnovovat (žádný [data-scan-pending]).
        var videosPage = await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos");
        Assert.DoesNotContain("data-scan-pending", videosPage);
        Assert.Equal("ClamAV 1.5.5/28215", a.ScanEngine);
        Assert.NotNull(a.ScannedAt);
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.AttachmentScanClean && e.UserName == "antivir");

        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var snapshot = await app.Db(db => db.Handovers.Where(h => h.CaseId == c.Id).Select(h => h.SnapshotJson).SingleAsync());
        var json = JsonDocument.Parse(snapshot).RootElement;
        Assert.Equal(HandoverSnapshot.CurrentSchema, json.GetProperty("schema").GetInt32());
        Assert.Contains("bez nálezu", json.GetProperty("antivirus").GetString());
    }

    [Fact]
    public async Task ZIP_se_zkontroluje_odesle_je_v_protokolu_a_MMCH_ho_jen_stahne()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        var zip = TestZip.Clean();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "podklady.zip", zip)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4())).StatusCode);
        var a = await AttachmentAsync(c.Id, "podklady.zip");
        Assert.Equal("application/zip", a.ContentType);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(zip)), a.Sha256);
        Assert.Null(a.DurationSeconds);

        await ScanAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);

        // PDF protokol: archiv jako příloha (název, velikost, SHA-256) a výsledek antivirové kontroly.
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        using (var doc = PdfDocument.Open(await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey))))
        {
            var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains("podklady.zip", text);
            Assert.Contains("Předané soubory", text);
            Assert.Contains("1 videozáznam a 1 archiv ZIP", text);
            Assert.Contains("Antivirová kontrola", text);
            Assert.Contains(a.Sha256!, Pdf.Flat(text));
        }

        // MMCH: archiv v seznamu, nikdy se nepřehrává, stahuje se jako application/zip s Content-Disposition attachment.
        var mmch = await MmchAsync();
        var detail = WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=videa"));
        Assert.Contains("podklady.zip", detail);
        Assert.Contains("archiv ZIP", detail);
        Assert.Contains(a.Sha256!, detail);
        Assert.DoesNotContain($"prehrat={a.Id}", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<video", await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=videa&prehrat={a.Id}"));
        foreach (var download in new[] { false, true })
        {
            var res = await mmch.GetAsync(MmchFileEndpoints.VideoUrl(c.Id, a.Id, download));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("application/zip", res.Content.Headers.ContentType!.MediaType);
            Assert.Equal("attachment", res.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Equal(zip, await res.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(2, (await app.AuditForCaseAsync(c.Id)).Count(e => e.Action == AuditService.Actions.AttachmentDownloaded && e.Target!.Contains(a.Id.ToString())));
    }

    [Fact]
    public async Task DAV_se_zkontroluje_antivirem_odesle_a_MMCH_ho_jen_stahne_jako_octet_stream()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        var dav = FakeVideo.Dav();
        var scansBefore = app.Clamd.Scans;
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera01_20261201.dav", dav)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "export.DAV", FakeVideo.DavDahuaHeader())).StatusCode);
        var a = await AttachmentAsync(c.Id, "kamera01_20261201.dav");
        Assert.Equal("application/octet-stream", a.ContentType);
        Assert.True(a.IsDav);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(dav)), a.Sha256);
        Assert.Null(a.DurationSeconds);                   // délku z DAV nečteme – zadává se ručně
        Assert.Equal(ScanStatus.Pending, a.ScanStatus);   // stejná antivirová kontrola jako u ostatních
        Assert.Contains("Délka videa", await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos"));

        await ScanAsync();
        Assert.Equal(ScanStatus.Clean, (await AttachmentAsync(c.Id, "kamera01_20261201.dav")).ScanStatus);
        Assert.True(app.Clamd.Scans >= scansBefore + 2);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);

        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        using (var doc = PdfDocument.Open(await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey))))
        {
            var text = string.Join("\n", doc.GetPages().Select(p => p.Text));
            Assert.Contains("kamera01_20261201.dav", text);
            Assert.Contains(a.Sha256!, Pdf.Flat(text));
        }

        // MMCH: žádné přehrání, poznámka o přehrávači Dahua, stažení jako application/octet-stream (attachment).
        var mmch = await MmchAsync();
        var detail = WebUtility.HtmlDecode(await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=videa"));
        Assert.Contains("kamera01_20261201.dav", detail);
        Assert.Contains("záznam Dahua DAV", detail);
        Assert.Contains("Smart Player", detail);
        Assert.DoesNotContain($"prehrat={a.Id}", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<video", await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=videa&prehrat={a.Id}"));
        foreach (var download in new[] { false, true })
        {
            var res = await mmch.GetAsync(MmchFileEndpoints.VideoUrl(c.Id, a.Id, download));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("application/octet-stream", res.Content.Headers.ContentType!.MediaType);
            Assert.Equal("attachment", res.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Equal(dav, await res.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task EICAR_v_ZIPu_skonci_v_karantene_s_auditem_a_avizem_bezpecnosti()
    {
        await CleanQueueAsync();
        var (user, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "nakazeny.zip", TestZip.Eicar())).StatusCode);
        var before = await AttachmentAsync(c.Id, "nakazeny.zip");
        var original = Path.Combine(app.StorageRoot, before.StorageKey);
        Assert.True(File.Exists(original));

        await ScanAsync();
        var a = await AttachmentAsync(c.Id, "nakazeny.zip");
        Assert.Equal(ScanStatus.Infected, a.ScanStatus);
        Assert.Equal("Eicar-Test-Signature", a.ScanResult);
        Assert.Equal($"quarantine/{a.Id:N}", a.StorageKey);
        Assert.False(File.Exists(original));
        var quarantined = Path.Combine(app.StorageRoot, a.StorageKey);
        Assert.True(File.Exists(quarantined));
        var sidecar = await File.ReadAllTextAsync(quarantined + ".json");
        Assert.Contains("Eicar-Test-Signature", sidecar);
        Assert.Contains(a.Sha256!, sidecar);

        var ev = Assert.Single(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.AttachmentInfected);
        Assert.False(ev.Success);
        Assert.Contains("Eicar-Test-Signature", ev.Detail);

        var mail = await app.Db(db => db.OutboxEmails.AsNoTracking()
            .Where(m => m.Kind == OutboxKind.Security && m.Body.Contains(a.Id.ToString())).SingleAsync());
        Assert.Contains("bezpecnost@example.invalid", mail.To);
        Assert.Contains("Eicar-Test-Signature", mail.Body);
        Assert.Contains(user.UserName!, mail.Body);
        foreach (var secret in new[] { c.OffenderName, c.CaseNumber, c.Title, "nakazeny.zip" })
            Assert.DoesNotContain(secret, mail.Body + mail.Subject);

        // PČR: soubor je označený, případ nejde odeslat; odebrání smaže záznam, ale karanténa zůstává pro správce.
        Assert.Contains("Zavirovaný", WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos")));
        Assert.Contains("zachytila antivirová kontrola", await (await client.SubmitAsync(c.Id)).Content.ReadAsStringAsync());
        Assert.Equal(CaseStatus.Draft, (await app.GetCaseAsync(c.Id))!.Status);
        var remove = await client.PostFormAsync($"/Pcr/Cases/{c.Id}/Videos?handler=Remove", new() { ["attachmentId"] = a.Id.ToString() },
            tokenFrom: $"/Pcr/Cases/{c.Id}/Videos");
        Assert.True(remove.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK);
        Assert.False(await app.Db(db => db.Attachments.AnyAsync(x => x.Id == a.Id)));
        Assert.True(File.Exists(quarantined));
    }

    [Fact]
    public async Task Sifrovany_ZIP_i_ZIP_bomba_jsou_zablokovane_bez_ohledu_na_clamd()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "sifrovany.zip", TestZip.Encrypted())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "bomba.zip", TestZip.Bomb(3))).StatusCode);
        var scansBefore = app.Clamd.Scans;

        await ScanAsync();
        var enc = await AttachmentAsync(c.Id, "sifrovany.zip");
        Assert.Equal(ScanStatus.Infected, enc.ScanStatus);
        Assert.Equal(ZipInspector.Encrypted, enc.ScanResult);
        var bomb = await AttachmentAsync(c.Id, "bomba.zip");
        Assert.Equal(ScanStatus.Infected, bomb.ScanStatus);
        Assert.Equal(ZipInspector.Bomb, bomb.ScanResult);
        Assert.Equal(scansBefore, app.Clamd.Scans); // zachytila je už kontrola archivu v aplikaci
        Assert.Contains("šifrovaný archiv", WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos")));
    }

    [Theory]
    [InlineData("video_jako.zip", "mp4")]
    [InlineData("program.zip", "exe")]
    [InlineData("archiv_jako.mp4", "zip")]
    [InlineData("video_jako.dav", "mp4")]
    [InlineData("program.dav", "exe")]
    [InlineData("dahua_jako.mp4", "dav")]
    public async Task Podvrzena_pripona_je_odmitnuta(string name, string content)
    {
        var (_, client, c) = await DraftAsync();
        var bytes = content switch { "mp4" => FakeVideo.Mp4(), "exe" => FakeVideo.Exe(), "dav" => FakeVideo.Dav(), _ => TestZip.Clean() };
        var res = await client.UploadAsync(c.Id, name, bytes);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
        var a = await AttachmentAsync(c.Id, name);
        Assert.Equal(AttachmentStatus.Failed, a.Status);
        Assert.Contains("neodpovídá", a.FailureReason);
        Assert.False(File.Exists(Path.Combine(app.StorageRoot, a.StorageKey)));
    }

    [Fact]
    public async Task Nedostupny_clamd_soubor_zustane_ve_stavu_Kontroluje_se_a_neuvolni_se()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4())).StatusCode);

        app.Clamd.Mode = FakeClamd.Behavior.Refuse;
        Assert.Equal(ScanBatchOutcome.Unavailable, await ScanAsync());
        Assert.Equal(ScanBatchOutcome.Unavailable, await ScanAsync());
        var a = await AttachmentAsync(c.Id, "kamera.mp4");
        Assert.Equal(ScanStatus.Pending, a.ScanStatus);
        Assert.Equal(2, a.ScanAttempts);
        Assert.False(a.Released);
        Assert.Contains("se ještě kontroluje antivirem", await (await client.SubmitAsync(c.Id)).Content.ReadAsStringAsync());

        // Stav antiviru u správce.
        var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
        Assert.Contains("Antivir (clamd) neodpovídá", WebUtility.HtmlDecode(await admin.GetStringAsync("/")));

        app.Clamd.Mode = FakeClamd.Behavior.Normal;
        Assert.Equal(ScanBatchOutcome.Worked, await ScanAsync());
        Assert.Equal(ScanStatus.Clean, (await AttachmentAsync(c.Id, "kamera.mp4")).ScanStatus);
    }

    [Fact]
    public async Task Kontrola_ktera_opakovane_nedobehne_skonci_Chybou_kontroly_a_spravce_ji_muze_zopakovat()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "dlouhy.mp4", FakeVideo.Mp4())).StatusCode);

        app.Clamd.Mode = FakeClamd.Behavior.Hang;
        Assert.Equal(ScanBatchOutcome.Unavailable, await ScanAsync()); // 1. časový limit – zůstává ve frontě
        Assert.Equal(ScanStatus.Pending, (await AttachmentAsync(c.Id, "dlouhy.mp4")).ScanStatus);
        await ScanAsync();                                              // 2. časový limit = MaxTimeouts
        var a = await AttachmentAsync(c.Id, "dlouhy.mp4");
        Assert.Equal(ScanStatus.Error, a.ScanStatus);
        Assert.Contains("Chyba kontroly", WebUtility.HtmlDecode(await client.GetStringAsync($"/Pcr/Cases/{c.Id}/Videos")));
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.AttachmentScanError);

        app.Clamd.Mode = FakeClamd.Behavior.Normal;
        var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
        var home = WebUtility.HtmlDecode(await admin.GetStringAsync("/"));
        Assert.Contains("clamd odpovídá", home);
        Assert.Contains("ClamAV 1.5.5", home);
        Assert.Contains("28215", home);
        Assert.Contains("antivir-znovu", home);
        var res = await admin.PostFormAsync("/?handler=Rescan", [], tokenFrom: "/");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(ScanStatus.Pending, (await AttachmentAsync(c.Id, "dlouhy.mp4")).ScanStatus);
        Assert.True(await app.Db(db => db.AuditEvents.AnyAsync(e => e.Action == AuditService.Actions.AttachmentRescanRequested)));
        await ScanAsync();
        Assert.Equal(ScanStatus.Clean, (await AttachmentAsync(c.Id, "dlouhy.mp4")).ScanStatus);

        // PČR nesmí spustit novou kontrolu (Forbid = přesměrování na „Přístup odepřen“, stav se nezmění).
        await app.Db(db => db.Attachments.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ScanStatus, ScanStatus.Error)));
        var forbidden = await client.PostFormAsync("/?handler=Rescan", [], tokenFrom: "/");
        Assert.Contains("AccessDenied", forbidden.Headers.Location?.ToString());
        Assert.Equal(ScanStatus.Error, (await AttachmentAsync(c.Id, "dlouhy.mp4")).ScanStatus);
        await app.WithScopeAsync(sp => sp.GetRequiredService<AntivirusScanner>().RequeueErrorsAsync());
        await ScanAsync();
    }

    [Fact]
    public async Task MMCH_nestahne_ani_neprehraje_soubor_ktery_neni_Cisty()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4())).StatusCode);
        await ScanAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SubmitAsync(c.Id)).StatusCode);
        var a = await AttachmentAsync(c.Id, "kamera.mp4");

        // Např. nová kontrola starších souborů po zapnutí antiviru: do výsledku „Čistý“ je soubor nepřístupný.
        foreach (var status in new[] { ScanStatus.Pending, ScanStatus.Error, ScanStatus.Infected })
        {
            await app.Db(db => db.Attachments.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ScanStatus, status)));
            var mmch = await MmchAsync();
            Assert.Equal(HttpStatusCode.Conflict, (await mmch.GetAsync(MmchFileEndpoints.VideoUrl(c.Id, a.Id, download: true))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await mmch.GetAsync(MmchFileEndpoints.VideoUrl(c.Id, a.Id))).StatusCode);
            var page = await mmch.GetStringAsync($"/Mmch/Cases/{c.Id}?tab=videa&prehrat={a.Id}");
            Assert.DoesNotContain("<video", page);
            Assert.DoesNotContain(MmchFileEndpoints.VideoUrl(c.Id, a.Id, download: true), page);
        }
        Assert.Contains(await app.AuditForCaseAsync(c.Id), e => e.Action == AuditService.Actions.AccessDenied && e.Detail!.Contains("antivir="));
    }

    [Fact]
    public async Task Po_zapnuti_antiviru_se_drive_nekontrolovane_soubory_zaradi_ke_kontrole()
    {
        await CleanQueueAsync();
        var (_, client, c) = await DraftAsync();
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "stary.mp4", FakeVideo.Mp4())).StatusCode);
        var a = await AttachmentAsync(c.Id, "stary.mp4");
        await app.Db(db => db.Attachments.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ScanStatus, ScanStatus.NotScanned)));

        var n = await app.WithScopeAsync(sp => sp.GetRequiredService<AntivirusScanner>().RequeueNotScannedAsync());
        Assert.True(n >= 1);
        Assert.Equal(ScanStatus.Pending, (await AttachmentAsync(c.Id, "stary.mp4")).ScanStatus);
        await ScanAsync();
        Assert.Equal(ScanStatus.Clean, (await AttachmentAsync(c.Id, "stary.mp4")).ScanStatus);
    }

    [Fact]
    public async Task Prikaz_antivirus_test_overi_EICAR_a_cista_data()
    {
        app.Clamd.Mode = FakeClamd.Behavior.Normal;
        var output = new StringWriter();
        Assert.Equal(0, await CliCommands.RunAsync(app.Services, ["antivirus-test"], output, TextWriter.Null));
        Assert.Contains("Eicar-Test-Signature", output.ToString());
        Assert.Contains("antivir funguje", output.ToString());

        app.Clamd.Mode = FakeClamd.Behavior.Refuse;
        try { Assert.Equal(7, await CliCommands.RunAsync(app.Services, ["antivirus-test"], TextWriter.Null, TextWriter.Null)); }
        finally { app.Clamd.Mode = FakeClamd.Behavior.Normal; }
    }

    [Fact]
    public async Task Limit_velikosti_souboru_se_srovna_s_limitem_antiviru()
    {
        var upload = await app.WithScopeAsync(sp => Task.FromResult(sp.GetRequiredService<UploadService>().MaxFileBytes));
        Assert.Equal(4000L * 1024 * 1024, upload);
    }
}

/// <summary>Skartace maže i soubor v karanténě a jeho popis.</summary>
public class AntivirusShredTests(ShredAppFactory app) : IClassFixture<ShredAppFactory>
{
    [Fact]
    public async Task Skartace_smaze_soubor_v_karantene_i_jeho_popis()
    {
        var c = await app.SubmittedCaseAsync();
        var a = await app.Db(db => db.Attachments.AsNoTracking().FirstAsync(x => x.CaseId == c.Id));
        var key = $"quarantine/{a.Id:N}";
        Directory.CreateDirectory(Path.Combine(app.StorageRoot, "quarantine"));
        File.Move(Path.Combine(app.StorageRoot, a.StorageKey), Path.Combine(app.StorageRoot, key));
        await File.WriteAllTextAsync(Path.Combine(app.StorageRoot, key + ".json"), "{\"finding\":\"Synteticky-Nalez\"}");
        await app.Db(db => db.Attachments.Where(x => x.Id == a.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.StorageKey, key).SetProperty(x => x.ScanStatus, ScanStatus.Infected)));

        var run = await app.WithScopeAsync(sp => sp.GetRequiredService<ShredJob>().RunAsync());
        Assert.Null(run.Error);
        Assert.Null(await app.GetCaseAsync(c.Id));
        Assert.False(File.Exists(Path.Combine(app.StorageRoot, key)));
        Assert.False(File.Exists(Path.Combine(app.StorageRoot, key + ".json")));
    }
}

/// <summary>
/// Skutečný ClamAV (scripts/test.sh spustí kontejner clamav/clamav se stejným clamd.conf jako produkce a předá TEST_CLAMD=host:port).
/// Bez TEST_CLAMD testy SELŽOU – nedostupný test se nesmí vydávat za úspěšný.
/// </summary>
public class RealClamdTests
{
    private static ClamdClient Client(string? host = null, int? port = null)
    {
        var env = Environment.GetEnvironmentVariable("TEST_CLAMD");
        Assert.False(string.IsNullOrWhiteSpace(env), "TEST_CLAMD není nastavené – spusťte testy přes scripts/test.sh (spustí skutečný clamd).");
        var parts = env!.Split(':');
        return new ClamdClient(Options.Create(new AntivirusOptions
        {
            Enabled = true, Host = host ?? parts[0], Port = port ?? int.Parse(parts[1]), TimeoutSeconds = 120, ConnectTimeoutSeconds = 3,
        }));
    }

    private static async Task<ClamdScanResult> ScanAsync(byte[] data) => await Client().ScanAsync(new MemoryStream(data));

    [Fact]
    public async Task Skutecny_clamd_odpovida_a_ma_virovou_databazi()
    {
        Assert.Equal("PONG", await Client().CommandAsync("PING"));
        var v = await Client().VersionAsync();
        Assert.StartsWith("ClamAV 1.", v.Engine);
        Assert.NotNull(v.DatabaseVersion);
    }

    [Fact]
    public async Task Skutecny_clamd_najde_EICAR_v_komprimovanem_ZIPu_a_cisty_ZIP_pusti()
    {
        var found = await ScanAsync(TestZip.Eicar(CompressionLevel.Optimal));
        Assert.Equal(ClamdVerdict.Found, found.Verdict);
        Assert.Contains("Eicar", found.Detail);
        Assert.Equal(ClamdVerdict.Clean, (await ScanAsync(TestZip.Clean())).Verdict);
        Assert.Equal(ClamdVerdict.Clean, (await ScanAsync(FakeVideo.Mp4(2 * 1024 * 1024))).Verdict);
    }

    [Fact]
    public async Task Skutecny_clamd_zablokuje_sifrovany_archiv_a_hluboke_vnoreni()
    {
        var enc = await ScanAsync(TestZip.Encrypted());
        Assert.Equal(ClamdVerdict.Found, enc.Verdict);
        Assert.StartsWith("Heuristics.Encrypted", enc.Detail);
        var deep = await ScanAsync(TestZip.Nested(20));
        Assert.Equal(ClamdVerdict.Found, deep.Verdict);
        Assert.StartsWith("Heuristics.Limits.Exceeded", deep.Detail);
    }

    [Fact]
    public async Task Nedostupny_clamd_je_vyjimka_ne_vysledek()
    {
        var down = Client(host: "127.0.0.1", port: 1);
        await Assert.ThrowsAsync<ClamdUnavailableException>(() => down.ScanAsync(new MemoryStream(TestZip.Clean())));
        await Assert.ThrowsAsync<ClamdUnavailableException>(() => down.VersionAsync());
    }
}
