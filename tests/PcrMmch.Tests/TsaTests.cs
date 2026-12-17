using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Tests;

/// <summary>Příkaz tsa-test a důvěra k TSA s certifikátem z interní CA (Seal:TsaCaFile). Jen syntetické certifikáty.</summary>
public class TsaTests
{
    private const string User = "zaznamy.pcr@example.invalid";            // přihlašovací jméno se zavináčem jako u skutečné TSA
    private const string Password = "Synteticke-Heslo-TSA-42";

    private static SealService Service(string? url, Func<HttpMessageHandler> handler, TsaTrust? trust = null, string? user = User) =>
        Build(new SealOptions { TsaUrl = url, TsaUsername = user, TsaPassword = user is null ? null : Password, TsaTimeoutSeconds = 5 }, handler, trust);

    private static SealService Build(SealOptions o, Func<HttpMessageHandler> handler, TsaTrust? trust)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(SealService.TsaHttpClient).ConfigurePrimaryHttpMessageHandler(handler);
        return new SealService(Options.Create(o), NullLogger<SealService>.Instance, TimeProvider.System,
            services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>(), trust);
    }

    private static async Task<(int Code, string Out, string Err)> Cli(SealService svc)
    {
        var services = new ServiceCollection().AddSingleton(svc).BuildServiceProvider();
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = await CliCommands.RunAsync(services, ["tsa-test"], o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static string WritePem(params X509Certificate2[] certs)
    {
        var path = Path.Combine(Path.GetTempPath(), "pcrmmch-ca-" + Guid.NewGuid().ToString("N") + ".pem");
        File.WriteAllText(path, string.Concat(certs.Select(c => c.ExportCertificatePem() + "\n")));
        return path;
    }

    [Fact]
    public async Task Tsa_test_vypise_cas_a_vydavatele_a_posle_Basic_se_zavinacem()
    {
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        var tsa = new FakeTsa(tsaCert) { RequiredLogin = $"{User}:{Password}" };
        using var svc = Service("https://tsa.example.invalid/secusign/tsa.ashx", () => tsa);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        var (code, output, err) = await Cli(svc);

        Assert.Equal(0, code);
        Assert.Equal("", err);
        Assert.Equal(1, tsa.Requests);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}")), tsa.LastAuthorization);
        Assert.Contains("application/timestamp-query", output);
        Assert.Contains("2.16.840.1.101.3.4.2.1 (SHA-256)", output);
        Assert.Contains($"uživatel {User}, heslo nastavené", output);
        Assert.Contains("VYDAVATEL TSA:      CN=Testovací TSA", output);
        Assert.Contains("EKU timeStamping ano", output);
        Assert.Contains("ČAS RAZÍTKA:        " + before.UtcDateTime.ToString("yyyy-MM-dd"), output);
        Assert.Contains("NEDŮVĚRYHODNÝ", output);                    // self-signed TSA není v systémovém úložišti
        Assert.DoesNotContain(Password, output);
    }

    [Fact]
    public async Task Tsa_test_s_CA_souborem_overi_retezec_certifikatu_TSA()
    {
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        var pem = WritePem(tsaCert);
        try
        {
            using var trust = new TsaTrust(pem);
            var tsa = new FakeTsa(tsaCert);
            using var svc = Service("https://tsa.example.invalid/tsr", () => tsa, trust, user: null);
            var (code, output, _) = await Cli(svc);
            Assert.Equal(0, code);
            Assert.Contains("Řetězec cert. TSA:  důvěryhodný (CA ze souboru " + pem, output);
            Assert.Contains("bez přihlášení", output);
        }
        finally { File.Delete(pem); }
    }

    [Fact]
    public async Task Tsa_test_kody_chyb_nenastaveno_HTTP_a_neplatna_odpoved()
    {
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        using (var none = Service(null, () => new FakeTsa(tsaCert)))
            Assert.Equal(2, (await Cli(none)).Code);

        var down = new FakeTsa(tsaCert) { Fail = true };
        using (var svc = Service("https://tsa.example.invalid/tsr", () => down))
        {
            var (code, _, err) = await Cli(svc);
            Assert.Equal(7, code);
            Assert.Contains("TSA vrátila HTTP 503", err);
        }

        var wrong = new FakeTsa(tsaCert) { RequiredLogin = $"{User}:jine-heslo" };
        using (var svc = Service("https://tsa.example.invalid/tsr", () => wrong))
        {
            var (code, _, err) = await Cli(svc);
            Assert.Equal(7, code);
            Assert.Contains("TSA odmítla přihlášení (HTTP 401)", err);
            Assert.DoesNotContain(Password, err);
        }

        var garbage = new FakeTsa(tsaCert) { Garbage = true };
        using (var svc = Service("https://tsa.example.invalid/tsr", () => garbage, user: null))
            Assert.Equal(8, (await Cli(svc)).Code);
    }

    [Fact]
    public async Task Chybny_CA_soubor_TSA_se_nevola()
    {
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        using var trust = new TsaTrust("/neexistuje/ca.pem");
        Assert.Equal("Soubor nenalezen.", trust.Problem);
        var tsa = new FakeTsa(tsaCert);
        using var svc = Service("https://tsa.example.invalid/tsr", () => tsa, trust);
        var (code, _, err) = await Cli(svc);
        Assert.Equal(7, code);
        Assert.Contains("soubor CA (/neexistuje/ca.pem) nelze použít", err);
        Assert.Equal(0, tsa.Requests);
    }

    [Fact]
    public void CA_soubor_PEM_s_mezilehlou_a_DER()
    {
        var (root, inter, leaf) = Pki("tsa.example.invalid");
        var pem = WritePem(root, inter);
        var der = Path.ChangeExtension(pem, ".cer");
        var onlyInter = WritePem(inter);
        try
        {
            File.WriteAllBytes(der, root.RawData);
            using (var t = new TsaTrust(pem)) { Assert.Null(t.Problem); Assert.Single(t.Roots); Assert.Single(t.Intermediates); }
            using (var t = new TsaTrust(der)) { Assert.Null(t.Problem); Assert.Single(t.Roots); }
            using (var t = new TsaTrust(onlyInter)) Assert.Equal("Soubor neobsahuje kořenový (self-signed) certifikát CA.", t.Problem);
            File.WriteAllText(der, "nesmysl");
            using (var t = new TsaTrust(der)) Assert.Equal("Soubor není certifikát ve formátu PEM ani DER.", t.Problem);
            using (var t = new TsaTrust("  ")) { Assert.Null(t.CaFile); Assert.Null(t.ChainPolicy()); }
        }
        finally { File.Delete(pem); File.Delete(der); File.Delete(onlyInter); root.Dispose(); inter.Dispose(); leaf.Dispose(); }
    }

    /// <summary>
    /// Skutečné HTTPS (Kestrel na 127.0.0.1) s certifikátem z testovací „interní CA“ (kořen → mezilehlá → server, server
    /// posílá jen svůj certifikát): bez CA souboru TLS selže, s CA souborem projde, jiné jméno serveru selže vždy.
    /// </summary>
    [Fact]
    public async Task HTTPS_k_TSA_s_interni_CA()
    {
        var (root, inter, leaf) = Pki("localhost");
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        var tsa = new FakeTsa(tsaCert);
        var b = WebApplication.CreateSlimBuilder();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(leaf)));
        await using var server = b.Build();
        server.MapPost("/tsr", async (HttpRequest r) =>
        {
            using var ms = new MemoryStream();
            await r.Body.CopyToAsync(ms);
            return Results.Bytes(tsa.Respond(ms.ToArray()), "application/timestamp-reply");
        });
        await server.StartAsync();
        var port = new Uri(server.Urls.First()).Port;
        var pem = WritePem(root, inter);
        try
        {
            using (var plain = new TsaTrust((string?)null))
            using (var svc = Service($"https://localhost:{port}/tsr", plain.CreateHandler, plain, user: null))
            {
                var (code, _, err) = await Cli(svc);
                Assert.Equal(7, code);
                Assert.Contains("TLS – certifikát serveru TSA nebyl přijat", err);
                Assert.Contains("SEAL_TSA_CA_FILE", err);
            }
            using (var trust = new TsaTrust(pem))
            {
                using (var svc = Service($"https://localhost:{port}/tsr", trust.CreateHandler, trust, user: null))
                {
                    var (code, output, err) = await Cli(svc);
                    Assert.True(code == 0, err);
                    Assert.Contains("HTTP 200, application/timestamp-reply", output);
                    Assert.Contains("jen CA ze souboru " + pem, output);
                }
                using (var svc = Service($"https://127.0.0.1:{port}/tsr", trust.CreateHandler, trust, user: null))
                {
                    var (code, _, err) = await Cli(svc);
                    Assert.Equal(7, code);                       // certifikát zní na „localhost“, ne na 127.0.0.1
                    Assert.Contains("TLS", err);
                }
            }
        }
        finally
        {
            File.Delete(pem);
            await server.StopAsync();
            root.Dispose(); inter.Dispose(); leaf.Dispose();
        }
    }

    /// <summary>Syntetická PKI: kořenová CA → mezilehlá CA → certifikát serveru pro <paramref name="dns"/>.</summary>
    private static (X509Certificate2 Root, X509Certificate2 Intermediate, X509Certificate2 Leaf) Pki(string dns)
    {
        var now = DateTimeOffset.UtcNow;
        static CertificateRequest Ca(string cn, RSA key)
        {
            var r = new CertificateRequest($"CN={cn}, O=Syntetické město, C=CZ", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            r.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            r.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(r.PublicKey, false));
            return r;
        }
        using var rootKey = RSA.Create(2048);
        var root = Ca("Testovací kořenová CA", rootKey).CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
        using var interKey = RSA.Create(2048);
        using var interPub = Ca("Testovací vydávající CA", interKey).Create(root, now.AddDays(-1), now.AddYears(2), RandomNumberGenerator.GetBytes(8));
        var inter = interPub.CopyWithPrivateKey(interKey);
        using var leafKey = RSA.Create(2048);
        var lr = new CertificateRequest($"CN={dns}", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dns);
        lr.CertificateExtensions.Add(san.Build());
        lr.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        lr.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        lr.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var leafPub = lr.Create(inter, now.AddHours(-1), now.AddDays(30), RandomNumberGenerator.GetBytes(8));
        using var leafWithKey = leafPub.CopyWithPrivateKey(leafKey);
        var leaf = X509CertificateLoader.LoadPkcs12(leafWithKey.Export(X509ContentType.Pkcs12), null);
        var interOnly = X509CertificateLoader.LoadCertificate(inter.RawData);
        inter.Dispose();
        return (root, interOnly, leaf);
    }
}
