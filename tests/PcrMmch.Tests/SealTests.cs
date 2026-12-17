using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Handovers;
using UglyToad.PdfPig;

namespace PcrMmch.Tests;

/// <summary>Syntetické certifikáty pro testy pečeti (self-signed, žádný skutečný certifikát).</summary>
public static class TestCerts
{
    public const string Organization = "Syntetické město (testovací pečeť)";

    public static X509Certificate2 SelfSigned(string cn = "Testovací pečeť PČR-MMCH", DateTimeOffset? notAfter = null, bool ecdsa = false, bool timestamping = false)
    {
        var subject = new X500DistinguishedName($"CN={cn}, O={Organization}, C=CZ");
        using var rsa = ecdsa ? null : RSA.Create(2048);
        using var ec = ecdsa ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        var req = ecdsa ? new CertificateRequest(subject, ec!, HashAlgorithmName.SHA256)
                        : new CertificateRequest(subject, rsa!, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        if (timestamping)
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddYears(2));
    }

    public static string WritePfx(X509Certificate2 cert, string password)
    {
        var path = Path.Combine(Path.GetTempPath(), "pcrmmch-pecet-" + Guid.NewGuid().ToString("N") + ".pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pkcs12, password));
        return path;
    }
}

/// <summary>Testovací autorita časových razítek (RFC 3161) – odpověď TimeStampResp podepsaná self-signed certifikátem.</summary>
public sealed class FakeTsa(X509Certificate2 cert) : HttpMessageHandler
{
    public int Requests { get; private set; }
    public bool Fail { get; set; }
    /// <summary>Vyžadované přihlášení (HTTP Basic „jméno:heslo“); null = bez přihlášení.</summary>
    public string? RequiredLogin { get; set; }
    public string? LastAuthorization { get; private set; }
    /// <summary>Odpověď, která není TimeStampResp (test neplatné odpovědi).</summary>
    public bool Garbage { get; set; }

    public byte[] Respond(byte[] query)
    {
        // Formát požadavku podle RFC 3161 tak, jak ho aplikace posílá: SHA-256, nonce, certReq.
        Assert.True(Rfc3161TimestampRequest.TryDecode(query, out var req, out _));
        Assert.Equal(1, req!.Version);
        Assert.Equal("2.16.840.1.101.3.4.2.1", req.HashAlgorithmId.Value);
        Assert.Equal(32, req.GetMessageHash().Length);
        Assert.NotNull(req.GetNonce());
        Assert.True(req.RequestSignerCertificate);
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            w.WriteInteger(1);
            w.WriteObjectIdentifier("1.2.3.4.1");
            using (w.PushSequence())
            {
                using (w.PushSequence()) { w.WriteObjectIdentifier(req!.HashAlgorithmId.Value!); w.WriteNull(); }
                w.WriteOctetString(req.GetMessageHash().Span);
            }
            w.WriteInteger(Random.Shared.Next(1, int.MaxValue));
            w.WriteGeneralizedTime(DateTimeOffset.UtcNow, omitFractionalSeconds: true);
            if (req.GetNonce() is { } nonce) w.WriteInteger(nonce.Span);
        }
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), w.Encode()), detached: false);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, cert) { DigestAlgorithm = PdfSealer.Sha256Oid, IncludeOption = X509IncludeOption.EndCertOnly };
        signer.SignedAttributes.Add(new AsnEncodedData(PdfSealer.SigningCertificateV2Oid, PdfSealer.SigningCertificateV2(cert)));
        cms.ComputeSignature(signer, silent: true);
        var r = new AsnWriter(AsnEncodingRules.DER);
        using (r.PushSequence())
        {
            using (r.PushSequence()) r.WriteInteger(0);
            r.WriteEncodedValue(cms.Encode());
        }
        return r.Encode();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests++;
        if (Fail) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        LastAuthorization = request.Headers.Authorization?.ToString();
        if (RequiredLogin is not null && LastAuthorization != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(RequiredLogin)))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/timestamp-query", request.Content!.Headers.ContentType!.MediaType);
        if (Garbage) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x30, 0x03, 0x02, 0x01, 0x02]) };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Respond(await request.Content.ReadAsByteArrayAsync(ct))) };
    }
}

/// <summary>Kontrola zapečetěného PDF (stejná pravidla jako pdfsig / Adobe Reader: ByteRange, CMS, SubFilter).</summary>
public static class SealCheck
{
    public sealed record Result(SignedCms Cms, int[] ByteRange, string SigDict);

    public static Result Verify(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var sig = Regex.Match(text, @"<< /Type /Sig .*?/ByteRange \[0 (\d+) (\d+) (\d+)\]\s+/Contents <([0-9A-F]+)>(.*?)>>", RegexOptions.Singleline);
        Assert.True(sig.Success, "Chybí slovník /Sig.");
        var br = new[] { 0, int.Parse(sig.Groups[1].Value), int.Parse(sig.Groups[2].Value), int.Parse(sig.Groups[3].Value) };
        Assert.Equal(pdf.Length, br[2] + br[3]);                                  // podpis pokrývá celý soubor kromě /Contents
        Assert.Equal('<', (char)pdf[br[1]]);
        Assert.Equal('>', (char)pdf[br[2] - 1]);
        var signed = pdf[..br[1]].Concat(pdf[br[2]..]).ToArray();
        // /Contents je doplněné nulami – délku CMS určí DER (nulový bajt může být i platným koncem podpisu).
        var raw = Convert.FromHexString(sig.Groups[4].Value);
        AsnDecoder.ReadEncodedValue(raw, AsnEncodingRules.BER, out _, out _, out var consumed);
        var cms = new SignedCms(new ContentInfo(PdfSealer.IdData, signed), detached: true);
        cms.Decode(raw.AsSpan(0, consumed));
        cms.CheckSignature(verifySignatureOnly: true);                           // podpis i message-digest nad ByteRange
        var si = cms.SignerInfos[0];
        Assert.Equal(PdfSealer.Sha256Oid.Value, si.DigestAlgorithm.Value);
        Assert.Contains(si.SignedAttributes.Cast<CryptographicAttributeObject>(), a => a.Oid.Value == PdfSealer.SigningCertificateV2Oid);
        Assert.DoesNotContain(si.SignedAttributes.Cast<CryptographicAttributeObject>(), a => a.Oid.Value == PdfSealer.SigningTimeOid);   // PAdES B-B
        Assert.Contains("/SubFilter /ETSI.CAdES.detached", sig.Value);
        return new Result(cms, br, sig.Value);
    }

    public static Rfc3161TimestampToken? Timestamp(SignedCms cms)
    {
        var attr = cms.SignerInfos[0].UnsignedAttributes.Cast<CryptographicAttributeObject>().FirstOrDefault(a => a.Oid.Value == PdfSealer.SignatureTimeStampOid);
        if (attr is null) return null;
        Assert.True(Rfc3161TimestampToken.TryDecode(attr.Values[0].RawData, out var token, out _));
        Assert.True(token!.VerifySignatureForSignerInfo(cms.SignerInfos[0], out _));
        return token;
    }
}

public class PdfSealerTests
{
    private static readonly BrandingOptions Branding = new();
    private static readonly DateTimeOffset At = new(2026, 12, 15, 13, 20, 31, TimeSpan.Zero);

    private static RenderedPdf Render(int videos, SealStamp? stamp) =>
        ProtocolPdf.RenderSealable(ProtocolLayoutTests.Snapshot(videos), Branding, "test", null, stamp);

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(false, 30)]
    public async Task Pecet_PAdES_B_B_nad_protokolem_s_viditelnym_razitkem(bool ecdsa, int videos)
    {
        using var cert = TestCerts.SelfSigned(ecdsa: ecdsa);
        var stamp = new SealStamp(SealService.Organization(cert), "Testovací pečeť PČR-MMCH", At);
        var doc = Render(videos, stamp);
        var sealedPdf = await PdfSealer.SealAsync(doc.Bytes, doc.SealArea!.Value.Page, doc.SealArea.Value.Rect, cert, [], At, "Předávací protokol PRE-2026-000123", null, default);

        Assert.Equal(doc.Bytes, sealedPdf[..doc.Bytes.Length]);                    // inkrementální aktualizace, původní bajty beze změny
        var r = SealCheck.Verify(sealedPdf);
        Assert.Equal(cert.Thumbprint, r.Cms.SignerInfos[0].Certificate!.Thumbprint);
        Assert.Null(SealCheck.Timestamp(r.Cms));
        Assert.Contains("/M (D:20261215142031+01'00')", r.SigDict);

        using var pdf = PdfDocument.Open(sealedPdf);
        var page = pdf.GetPage(doc.SealArea.Value.Page);
        var text = Pdf.Flat(page.Text);
        Assert.Contains(Pdf.Flat("Elektronicky zapečetěno"), text);
        Assert.Contains(Pdf.Flat(TestCerts.Organization), text);
        Assert.Contains(Pdf.Flat("15. 12. 2026 14:20:31 SEČ"), text);
        Assert.DoesNotContain(Pdf.Flat(ProtocolPdf.SealLabel), text);
        var widget = Assert.Single(page.ExperimentalAccess.GetAnnotations());
        Assert.Equal(doc.SealArea.Value.Rect.Left, widget.Rectangle.Left, 1);
        Assert.Equal(doc.SealArea.Value.Rect.Top, widget.Rectangle.Top, 1);
    }

    [Fact]
    public async Task Pecet_PAdES_B_T_s_casovym_razitkem()
    {
        using var cert = TestCerts.SelfSigned();
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        var tsa = new FakeTsa(tsaCert);
        var doc = Render(2, new SealStamp(TestCerts.Organization, "Testovací pečeť", At));
        var sealedPdf = await PdfSealer.SealAsync(doc.Bytes, doc.SealArea!.Value.Page, doc.SealArea.Value.Rect, cert, [], At, "test",
            (q, _) => Task.FromResult(tsa.Respond(q)), default);
        var token = SealCheck.Timestamp(SealCheck.Verify(sealedPdf).Cms);
        Assert.NotNull(token);
        Assert.Equal(tsaCert.Thumbprint, token!.AsSignedCms().SignerInfos[0].Certificate!.Thumbprint);
    }

    private sealed class CapturingLogger : ILogger<SealService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f) =>
            Lines.Add($"{level}: {f(state, ex)} {ex}");
    }

    private static SealService Service(string? path, string? password, CapturingLogger log, TimeProvider? time = null) =>
        new(Options.Create(new SealOptions { PfxPath = path, PfxPassword = password }), log, time ?? TimeProvider.System,
            new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>());

    [Fact]
    public async Task Chybne_heslo_jasna_hlaska_bez_hesla_a_PDF_bez_pecete()
    {
        const string password = "Spravne-Synteticke-Heslo-42";
        const string wrong = "Chybne-Synteticke-Heslo-77";
        using var cert = TestCerts.SelfSigned();
        var path = TestCerts.WritePfx(cert, password);
        try
        {
            var log = new CapturingLogger();
            using var svc = Service(path, wrong, log);
            Assert.False(svc.Ready);
            var status = svc.Status();
            Assert.True(status.Configured);
            Assert.Contains("chybné heslo", status.Problem);
            var line = Assert.Single(log.Lines);
            Assert.StartsWith("Error: Elektronická pečeť není k dispozici", line);
            Assert.All(log.Lines, l => { Assert.DoesNotContain(wrong, l); Assert.DoesNotContain(password, l); });

            var pdf = await svc.ProduceAsync(s => Render(1, s), "test", default);
            Assert.DoesNotContain("/Type /Sig", Encoding.Latin1.GetString(pdf));
            using var doc = PdfDocument.Open(pdf);
            Assert.Contains(Pdf.Flat(ProtocolPdf.SealLabel), Pdf.Flat(doc.GetPage(1).Text));

            var ok = new CapturingLogger();
            using var good = Service(path, password, ok);
            Assert.True(good.Ready);
            Assert.All(ok.Lines, l => Assert.DoesNotContain(password, l));
            SealCheck.Verify(await good.ProduceAsync(s => Render(1, s), "test", default));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Chybejici_soubor_a_nenastavena_pecet()
    {
        var log = new CapturingLogger();
        using var missing = Service("/neexistuje/pecet.pfx", "x", log);
        Assert.Equal("Soubor certifikátu nenalezen.", missing.Status().Problem);
        using var none = Service(null, null, new CapturingLogger());
        Assert.False(none.Status().Configured);
        Assert.False(none.Ready);
    }
}

/// <summary>Aplikace s testovací pečetí (self-signed .pfx v dočasném souboru) a testovací TSA.</summary>
public class SealAppFactory : AppFactory
{
    public const string PfxPassword = "Synteticke-Heslo-Pecete-2026";
    public readonly X509Certificate2 Cert;
    public readonly string PfxPath;
    public readonly FakeTsa Tsa;
    protected virtual DateTimeOffset NotAfter => DateTimeOffset.UtcNow.AddYears(2);
    protected virtual bool WithTsa => true;

    public SealAppFactory()
    {
        Cert = TestCerts.SelfSigned(notAfter: NotAfter);
        PfxPath = TestCerts.WritePfx(Cert, PfxPassword);
        Tsa = new FakeTsa(TestCerts.SelfSigned("Testovací TSA", timestamping: true));
    }

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Seal:PfxPath"] = PfxPath,
        ["Seal:PfxPassword"] = PfxPassword,
        ["Seal:TsaUrl"] = WithTsa ? "http://tsa.example.invalid/tsr" : null,
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s => s.AddHttpClient(SealService.TsaHttpClient).ConfigurePrimaryHttpMessageHandler(() => Tsa));
    }

    protected override Task AfterDropAsync()
    {
        File.Delete(PfxPath);
        return base.AfterDropAsync();
    }
}

public class ExpiringSealAppFactory : SealAppFactory
{
    protected override DateTimeOffset NotAfter => DateTimeOffset.UtcNow.AddDays(12);
    protected override bool WithTsa => false;
}

public class SealIntegrationTests(SealAppFactory app) : IClassFixture<SealAppFactory>
{
    [Fact]
    public async Task Protokol_je_zapeceteny_B_T_a_SHA256_je_z_finalniho_souboru_prevzeti_PDF_nevytvori()
    {
        var pcrUser = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var pcr = await app.LoggedInAsync(pcrUser);
        var c = await app.SeedCaseAsync(pcrUser);
        Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(30))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));

        var protocol = await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey));
        Assert.Equal(h.ProtocolSha256, Convert.ToHexStringLower(SHA256.HashData(protocol)));
        var r = SealCheck.Verify(protocol);
        Assert.Equal(app.Cert.Thumbprint, r.Cms.SignerInfos[0].Certificate!.Thumbprint);
        Assert.NotNull(SealCheck.Timestamp(r.Cms));
        Assert.Contains(PdfSealer.PdfText($"Předávací protokol {h.Number}"), r.SigDict);

        // Stažení vrací zapečetěný soubor (kontrola SHA-256 proti záznamu prochází).
        var mmchUser = await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch);
        var mmch = await app.LoggedInAsync(mmchUser);
        Assert.Equal(protocol, await mmch.GetByteArrayAsync($"/Mmch/Cases/{c.Id}?handler=Protocol"));

        var detail = $"/Mmch/Cases/{c.Id}";
        // Od 0.10.0 se při převzetí PDF potvrzení nevytváří – pečeť je jen na předávacím protokolu.
        await mmch.PostFormAsync($"{detail}?handler=Receive", new(), tokenFrom: detail);
        h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        Assert.Null(h.ReceiptStorageKey);
        Assert.Null(h.ReceiptSha256);
        Assert.Equal(CaseStatus.Received, (await app.GetCaseAsync(c.Id))!.Status);
    }

    [Fact]
    public async Task Vypadek_TSA_zapecteti_bez_razitka_a_predani_projde()
    {
        app.Tsa.Fail = true;
        try
        {
            var pcrUser = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
            var pcr = await app.LoggedInAsync(pcrUser);
            var c = await app.SeedCaseAsync(pcrUser);
            Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(5))).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
            var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
            var r = SealCheck.Verify(await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey)));
            Assert.Null(SealCheck.Timestamp(r.Cms));

            var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
            Assert.Contains("Časové razítko se nepodařilo získat", await admin.GetStringAsync("/"));
        }
        finally { app.Tsa.Fail = false; }
    }

    [Fact]
    public async Task Prehled_administrace_ukaze_vlastnika_a_platnost_pecete_bez_hesla()
    {
        var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
        var html = await admin.GetStringAsync("/");
        var start = html.IndexOf("id=\"pecet\"", StringComparison.Ordinal);
        var card = html[start..html.IndexOf("id=\"zmeny-uctu\"", start, StringComparison.Ordinal)];
        Assert.Contains("Testovací pečeť PČR-MMCH", card);
        Assert.Contains(AppTime.FormatDate(new DateTimeOffset(app.Cert.NotAfter.ToUniversalTime())), card);
        Assert.Contains("časové razítko zapnuto", card);
        Assert.DoesNotContain("pecet-chybi", card);
        Assert.DoesNotContain("pecet-konci", card);
        Assert.DoesNotContain(SealAppFactory.PfxPassword, html);
    }
}

public class ExpiringSealTests(ExpiringSealAppFactory app) : IClassFixture<ExpiringSealAppFactory>
{
    [Fact]
    public async Task Upozorneni_30_dni_pred_koncem_platnosti()
    {
        var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
        var html = await admin.GetStringAsync("/");
        Assert.Contains("id=\"pecet-konci\"", html);
        Assert.Contains("Platnost certifikátu pečeti končí", html);
    }
}

public class NoSealDashboardTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Bez_certifikatu_prehled_upozorni_ze_pecet_chybi_a_PDF_vznikne_jako_dosud()
    {
        var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
        var html = await admin.GetStringAsync("/");
        Assert.Contains("id=\"pecet-chybi\"", html);
        Assert.Contains("Elektronická pečeť není nastavena", html);
    }
}

public class SealHelpTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Napoveda_obsahuje_navod_na_overeni_pecete_v_Adobe_Readeru()
    {
        var html = await app.CreateBrowser().GetStringAsync("/Napoveda");
        Assert.Contains("id=\"overeni-pecete\"", html);
        Assert.Contains("Adobe Acrobat Reader", html);
        Assert.Contains("Panel podpisů", html);
    }
}

public class TsaLoginTests
{
    private sealed class ListLogger : ILogger<SealService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f) => Lines.Add($"{level}: {f(state, ex)} {ex}");
    }

    private const string TsaPassword = "Synteticke-Heslo-TSA-99";

    private static (SealService Svc, ListLogger Log, string Pfx, FakeTsa Tsa) Create(string tsaUrl, string? user, string? password, X509Certificate2 cert)
    {
        var pfx = TestCerts.WritePfx(cert, "pfx-heslo");
        var tsa = new FakeTsa(TestCerts.SelfSigned("Testovací TSA", timestamping: true)) { RequiredLogin = $"pecet-mmch:{TsaPassword}" };
        var services = new ServiceCollection();
        services.AddHttpClient(SealService.TsaHttpClient).ConfigurePrimaryHttpMessageHandler(() => tsa);
        var log = new ListLogger();
        var svc = new SealService(Options.Create(new SealOptions { PfxPath = pfx, PfxPassword = "pfx-heslo", TsaUrl = tsaUrl, TsaUsername = user, TsaPassword = password }),
            log, TimeProvider.System, services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>());
        return (svc, log, pfx, tsa);
    }

    private static RenderedPdf Render(SealStamp? s) => ProtocolPdf.RenderSealable(ProtocolLayoutTests.Snapshot(1), new(), "test", null, s);

    [Fact]
    public async Task Prihlaseni_k_TSA_Basic_razitko_ziskano()
    {
        using var cert = TestCerts.SelfSigned();
        var (svc, log, pfx, tsa) = Create("https://tsa.example.invalid/tsr", "pecet-mmch", TsaPassword, cert);
        try
        {
            Assert.True(svc.Status().TimestampLogin);
            var r = SealCheck.Verify(await svc.ProduceAsync(Render, "test", default));
            Assert.NotNull(SealCheck.Timestamp(r.Cms));
            Assert.StartsWith("Basic ", tsa.LastAuthorization);
            Assert.All(log.Lines, l => Assert.DoesNotContain(TsaPassword, l));
        }
        finally { svc.Dispose(); File.Delete(pfx); }
    }

    [Fact]
    public async Task Chybne_heslo_k_TSA_pecet_bez_razitka_a_hlaska_bez_hesla()
    {
        using var cert = TestCerts.SelfSigned();
        var (svc, log, pfx, _) = Create("https://tsa.example.invalid/tsr", "pecet-mmch", "Spatne-Heslo-TSA-11", cert);
        try
        {
            var r = SealCheck.Verify(await svc.ProduceAsync(Render, "test", default));
            Assert.Null(SealCheck.Timestamp(r.Cms));
            Assert.Contains("TSA odmítla přihlášení (HTTP 401)", svc.Status().LastError);
            Assert.All(log.Lines, l => { Assert.DoesNotContain("Spatne-Heslo-TSA-11", l); Assert.DoesNotContain(TsaPassword, l); });
        }
        finally { svc.Dispose(); File.Delete(pfx); }
    }

    [Fact]
    public async Task Heslo_k_TSA_se_po_HTTP_neposle()
    {
        using var cert = TestCerts.SelfSigned();
        var (svc, log, pfx, tsa) = Create("http://tsa.example.invalid/tsr", "pecet-mmch", TsaPassword, cert);
        try
        {
            Assert.Contains(log.Lines, l => l.Contains("není https://"));
            var r = SealCheck.Verify(await svc.ProduceAsync(Render, "test", default));
            Assert.Null(SealCheck.Timestamp(r.Cms));
            Assert.Equal(0, tsa.Requests);
        }
        finally { svc.Dispose(); File.Delete(pfx); }
    }
}
