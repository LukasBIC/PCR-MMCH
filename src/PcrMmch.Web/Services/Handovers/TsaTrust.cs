using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Důvěra pro HTTPS spojení k TSA. Bez <see cref="SealOptions.TsaCaFile"/> platí systémové úložiště kontejneru (veřejné CA).
/// Se souborem se certifikát serveru TSA ověřuje jen proti kořenovým CA ze souboru (např. interní AD CS města) – nemění se
/// tím důvěra pro SMTP ani nic jiného v kontejneru a obraz zůstává stejný pro všechna města.
/// Kontrola odvolání (CRL/OCSP) je vypnutá stejně jako ve výchozím HttpClientu (distribuční body interní CA často nejsou
/// z kontejneru dostupné); název serveru se ověřuje vždy.
/// </summary>
public sealed class TsaTrust : IDisposable
{
    public string? CaFile { get; }
    /// <summary>Proč soubor CA nejde použít (pak se TSA nevolá vůbec – raději bez razítka než s oslabeným ověřením).</summary>
    public string? Problem { get; }
    public IReadOnlyList<X509Certificate2> Roots { get; } = [];
    public IReadOnlyList<X509Certificate2> Intermediates { get; } = [];

    public TsaTrust(IOptions<SealOptions> options, ILogger<TsaTrust> log) : this(options.Value.TsaCaFile)
    {
        if (Problem is not null)
            log.LogError("Soubor CA pro TSA ({File}) nelze použít: {Problem} Časové razítko se nebude žádat.", CaFile, Problem);
        else if (CaFile is not null)
            log.LogInformation("TSA se ověřuje proti CA ze souboru {File}: {Roots}.", CaFile, string.Join("; ", Roots.Select(r => r.Subject)));
    }

    public TsaTrust(string? caFile)
    {
        if (string.IsNullOrWhiteSpace(caFile)) return;
        CaFile = caFile.Trim();
        try
        {
            var all = Load(CaFile);
            Roots = all.Where(IsSelfSigned).ToList();
            Intermediates = all.Where(c => !IsSelfSigned(c)).ToList();
            if (Roots.Count == 0) Problem = "Soubor neobsahuje kořenový (self-signed) certifikát CA.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Problem = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "Soubor nenalezen.",
                UnauthorizedAccessException => "Soubor nelze číst (oprávnění).",
                IOException => "Soubor nelze číst.",
                _ => "Soubor není certifikát ve formátu PEM ani DER.",
            };
        }
    }

    /// <summary>PEM (jeden i více certifikátů „BEGIN CERTIFICATE“) nebo jeden certifikát DER (typický .cer z Windows).</summary>
    public static X509Certificate2Collection Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        var col = new X509Certificate2Collection();
        if (text.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            col.ImportFromPem(text);
        else
            col.Add(X509CertificateLoader.LoadCertificate(bytes));
        if (col.Count == 0) throw new CryptographicException("Žádný certifikát.");
        return col;
    }

    public static bool IsSelfSigned(X509Certificate2 c) => c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData);

    /// <summary>Politika řetězce pro ověření serveru TSA i podpisového certifikátu razítka; null = systémové úložiště.</summary>
    public X509ChainPolicy? ChainPolicy()
    {
        if (CaFile is null || Problem is not null) return null;
        var p = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        p.CustomTrustStore.AddRange(Roots.ToArray());
        p.ExtraStore.AddRange(Intermediates.ToArray());
        return p;
    }

    public SocketsHttpHandler CreateHandler()
    {
        var h = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        if (CaFile is null) return h;
        if (Problem is not null)
            h.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => false;   // nikdy neoslabit ověření
        else
            h.SslOptions.CertificateChainPolicy = ChainPolicy();
        return h;
    }

    public void Dispose()
    {
        foreach (var c in Roots.Concat(Intermediates)) c.Dispose();
    }
}
