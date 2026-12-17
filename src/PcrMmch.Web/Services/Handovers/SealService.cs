using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;
using UglyToad.PdfPig.Core;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>Stav pečeti pro přehled administrace (bez hesla a bez obsahu certifikátu kromě vlastníka a platnosti).</summary>
public sealed record SealStatus(bool Configured, bool Ready, string? Owner, string? Issuer, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter,
    bool TimestampEnabled, bool TimestampLogin, string? Problem, string? LastError, DateTimeOffset? LastErrorAt);

/// <summary>
/// Elektronická pečeť PAdES: certifikát se načte jednou při startu (chyba = hláška v logu bez hesla, aplikace běží dál
/// bez pečeti). <see cref="ProduceAsync"/> vysází dokument s razítkem a zapečetí ho; když pečeť není k dispozici nebo
/// zapečetění selže, vrátí dokument bez pečeti (předání ani převzetí se tím nezablokuje).
/// </summary>
public sealed class SealService : IDisposable
{
    public const string TsaHttpClient = "seal-tsa";
    private readonly SealOptions o;
    private readonly ILogger<SealService> log;
    private readonly TimeProvider time;
    private readonly IHttpClientFactory http;
    private readonly TsaTrust? trust;
    private readonly X509Certificate2? cert;
    private readonly IReadOnlyList<X509Certificate2> chain = [];
    private readonly string? loadProblem;
    private string? lastError;
    private DateTimeOffset? lastErrorAt;

    public SealService(IOptions<SealOptions> options, ILogger<SealService> log, TimeProvider time, IHttpClientFactory http, TsaTrust? trust = null)
    {
        o = options.Value;
        this.log = log;
        this.time = time;
        this.http = http;
        this.trust = trust;
        if (!o.Configured) return;
        try
        {
            // Soubor se čte zvlášť, aby šlo rozlišit chybějící soubor / oprávnění od chybného hesla.
            var bytes = File.ReadAllBytes(o.PfxPath!.Trim());
            X509Certificate2Collection all;
            try { all = X509CertificateLoader.LoadPkcs12Collection(bytes, o.PfxPassword, X509KeyStorageFlags.EphemeralKeySet); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            cert = all.FirstOrDefault(c => c.HasPrivateKey);
            if (cert is null)
            {
                loadProblem = "Soubor certifikátu neobsahuje soukromý klíč.";
                foreach (var c in all) c.Dispose();
            }
            else
                chain = all.Where(c => !ReferenceEquals(c, cert)).ToList();
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Zpráva výjimky heslo neobsahuje; přesto ji neuvádíme celou – jen typ problému.
            loadProblem = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "Soubor certifikátu nenalezen.",
                UnauthorizedAccessException => "Soubor certifikátu nelze číst (oprávnění).",
                IOException => "Soubor certifikátu nelze číst.",
                _ => "Certifikát nelze načíst (chybné heslo nebo poškozený soubor PKCS#12).",
            };
        }
        if (loadProblem is not null)
            log.LogError("Elektronická pečeť není k dispozici: {Problem} Soubor: {Path}. PDF se vytvářejí bez pečeti.", loadProblem, o.PfxPath);
        else
            log.LogInformation("Elektronická pečeť načtena: {Owner}, platnost do {NotAfter:yyyy-MM-dd}, časové razítko: {Tsa}.",
                cert!.Subject, cert.NotAfter, o.SafeTsaUrl is null ? "vypnuto" : o.SafeTsaUrl.Host + (o.TsaLogin ? " (s přihlášením)" : ""));
            if (o.TsaLogin && o.SafeTsaUrl is { } tsaUrl && tsaUrl.Scheme != Uri.UriSchemeHttps)
                log.LogWarning("Přihlášení k TSA je nastavené, ale adresa TSA není https:// – razítko se nebude žádat (heslo se po HTTP neposílá).");
    }

    private string? ValidityProblem(DateTimeOffset now) =>
        cert is null ? null
        : now < cert.NotBefore.ToUniversalTime() ? "Certifikát ještě není platný."
        : now > cert.NotAfter.ToUniversalTime() ? "Platnost certifikátu skončila."
        : null;

    public bool Ready => cert is not null && ValidityProblem(time.GetUtcNow()) is null;

    public SealStatus Status()
    {
        var problem = !o.Configured ? null : loadProblem ?? ValidityProblem(time.GetUtcNow());
        return new SealStatus(o.Configured, Ready, cert?.Subject, cert?.Issuer,
            cert is null ? null : new DateTimeOffset(cert.NotBefore.ToUniversalTime()), cert is null ? null : new DateTimeOffset(cert.NotAfter.ToUniversalTime()),
            o.SafeTsaUrl is not null, o.TsaLogin, problem, lastError, lastErrorAt);
    }

    /// <summary>Upozornění na konec platnosti (Seal:WarnDays předem).</summary>
    public bool ExpiresSoon(SealStatus s) => s.NotAfter is { } end && end - time.GetUtcNow() <= TimeSpan.FromDays(o.WarnDays);

    public static string Organization(X509Certificate2 c) =>
        c.SubjectName.EnumerateRelativeDistinguishedNames().FirstOrDefault(r => r.GetSingleElementType().Value == "2.5.4.10")?.GetSingleElementValue()
        ?? c.GetNameInfo(X509NameType.SimpleName, false);

    /// <summary>
    /// Vysází dokument (s razítkem, je-li pečeť k dispozici) a zapečetí ho. <paramref name="render"/> dostane razítko nebo null
    /// a vrátí PDF a polohu rámečku pečeti.
    /// </summary>
    public async Task<byte[]> ProduceAsync(Func<SealStamp?, RenderedPdf> render, string reason, CancellationToken ct)
    {
        if (!Ready) return render(null).Bytes;
        var at = time.GetUtcNow();
        var stamp = new SealStamp(Organization(cert!), cert!.GetNameInfo(X509NameType.SimpleName, false), at);
        var doc = render(stamp);
        try
        {
            if (doc.SealArea is not { } area) throw new InvalidOperationException("Dokument nemá rámeček pro pečeť.");
            var url = o.SafeTsaUrl;
            PdfSealer.TimestampClient? tsa = url is null ? null : (query, token) => RequestTimestampAsync(url, query, token);
            try
            {
                return await PdfSealer.SealAsync(doc.Bytes, area.Page, area.Rect, cert, chain, at, reason, tsa, ct);
            }
            catch (Exception ex) when (tsa is not null && ex is HttpRequestException or TaskCanceledException or CryptographicException)
            {
                // Bez razítka (B-B) je pečeť stále platná; výpadek TSA nesmí zablokovat předání.
                // Zpráva výjimky neobsahuje heslo (jen naše texty / stavový kód / typ chyby).
                var why = ex is HttpRequestException { Message: var m } && (m.StartsWith("TSA ") || m.StartsWith("Přihlášení")) ? m : ex.GetType().Name;
                Remember($"Časové razítko se nepodařilo získat ({why}); dokument zapečetěn bez razítka.");
                log.LogWarning("Časové razítko z {Tsa} selhalo ({Error}); pečeť bez razítka (PAdES-B-B).", url!.Host, why);
                return await PdfSealer.SealAsync(doc.Bytes, area.Page, area.Rect, cert, chain, at, reason, null, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Remember($"Zapečetění selhalo ({ex.GetType().Name}); dokument vytvořen bez pečeti.");
            log.LogError("Zapečetění PDF selhalo ({Error}: {Message}); dokument se vytvoří bez pečeti.", ex.GetType().Name, ex.Message);
            return render(null).Bytes;
        }
    }

    private void Remember(string message)
    {
        lastError = message;
        lastErrorAt = time.GetUtcNow();
    }

    private async Task<byte[]> RequestTimestampAsync(Uri url, byte[] query, CancellationToken ct) =>
        (await SendTimestampQueryAsync(url, query, ct)).Body;

    private async Task<(byte[] Body, int Status, string? ContentType)> SendTimestampQueryAsync(Uri url, byte[] query, CancellationToken ct)
    {
        if (trust?.Problem is { } bad)
            throw new HttpRequestException($"TSA se nevolá: soubor CA ({trust.CaFile}) nelze použít – {bad}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, o.TsaTimeoutSeconds)));
        using var content = new ByteArrayContent(query);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        if (o.TsaLogin)
        {
            // Heslo jen přes HTTPS (přes HTTP by šlo po síti čitelně) – jinak se požadavek vůbec neodešle.
            if (url.Scheme != Uri.UriSchemeHttps)
                throw new HttpRequestException("Přihlášení k TSA vyžaduje adresu https://.");
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{o.TsaUsername!.Trim()}:{o.TsaPassword}")));
        }
        using var res = await http.CreateClient(TsaHttpClient).SendAsync(req, cts.Token);
        if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new HttpRequestException($"TSA odmítla přihlášení (HTTP {(int)res.StatusCode}) – zkontrolujte SEAL_TSA_USERNAME a SEAL_TSA_PASSWORD.");
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"TSA vrátila HTTP {(int)res.StatusCode} {res.ReasonPhrase}.", null, res.StatusCode);
        return (await res.Content.ReadAsByteArrayAsync(cts.Token), (int)res.StatusCode, res.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// Samostatný test TSA (příkaz <c>tsa-test</c>): razítko nad náhodnými 32 bajty, stejnou cestou jako při pečetění
    /// (stejný HttpClient, přihlášení i důvěra TLS). Nic se neukládá; nepotřebuje certifikát pečeti ani databázi.
    /// Výjimky: <see cref="InvalidOperationException"/> = TSA nenastavená, <see cref="HttpRequestException"/> /
    /// <see cref="TaskCanceledException"/> = spojení, <see cref="CryptographicException"/> = neplatná odpověď.
    /// </summary>
    public async Task<TsaTestResult> TestTimestampAsync(CancellationToken ct)
    {
        var url = o.SafeTsaUrl ?? throw new InvalidOperationException("SEAL_TSA_URL není nastavené (nebo není absolutní http/https adresa).");
        var data = RandomNumberGenerator.GetBytes(32);
        var request = Rfc3161TimestampRequest.CreateFromData(data, HashAlgorithmName.SHA256,
            nonce: RandomNumberGenerator.GetBytes(8), requestSignerCertificates: true);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var (body, status, contentType) = await SendTimestampQueryAsync(url, request.Encode(), ct);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        // ProcessResponse ověří stav „granted“, shodu otisku SHA-256 a nonce a podpis tokenu.
        var token = request.ProcessResponse(body, out _);
        if (!token.VerifySignatureForData(data, out var signer, token.AsSignedCms().Certificates) || signer is null)
            throw new CryptographicException("Podpis razítka nelze ověřit (TSA nevrátila svůj certifikát).");
        var info = token.TokenInfo;

        string chainResult;
        using (var chainCheck = new X509Chain())
        {
            if (trust?.ChainPolicy() is { } p) chainCheck.ChainPolicy = p;
            else chainCheck.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chainCheck.ChainPolicy.ExtraStore.AddRange(token.AsSignedCms().Certificates);
            chainCheck.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.8"));   // id-kp-timeStamping
            chainCheck.ChainPolicy.VerificationTime = info.Timestamp.UtcDateTime;
            chainResult = chainCheck.Build(signer)
                ? "důvěryhodný (" + (trust?.CaFile is null ? "systémové úložiště kontejneru" : "CA ze souboru " + trust.CaFile) + ")"
                : "NEDŮVĚRYHODNÝ: " + string.Join(", ", chainCheck.ChainStatus.Select(st => st.Status).Distinct());
        }
        var eku = signer.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault()?.EnhancedKeyUsages
            .Cast<Oid>().Any(e => e.Value == "1.3.6.1.5.5.7.3.8") == true;

        return new TsaTestResult(url, o.TsaLogin, o.TsaLogin ? o.TsaUsername!.Trim() : null, !string.IsNullOrEmpty(o.TsaPassword),
            trust?.CaFile, status, contentType, body.Length, elapsed,
            info.Timestamp, info.AccuracyInMicroseconds, info.PolicyId.Value ?? "?", info.HashAlgorithmId.Value ?? "?",
            Convert.ToHexString(info.GetSerialNumber().Span), info.GetNonce() is not null,
            signer.Subject, signer.Issuer, signer.SerialNumber, new DateTimeOffset(signer.NotAfter.ToUniversalTime()), eku, chainResult);
    }

    public void Dispose()
    {
        cert?.Dispose();
        foreach (var c in chain) c.Dispose();
    }
}

/// <summary>Výsledek příkazu tsa-test (bez hesla).</summary>
public sealed record TsaTestResult(Uri Url, bool Login, string? Username, bool PasswordSet, string? CaFile,
    int HttpStatus, string? ContentType, int ResponseBytes, TimeSpan Elapsed,
    DateTimeOffset GenTime, long? AccuracyMicroseconds, string PolicyId, string HashAlgorithmId, string SerialNumber, bool NonceReturned,
    string SignerSubject, string SignerIssuer, string SignerSerial, DateTimeOffset SignerNotAfter, bool SignerHasTimestampingEku, string SignerChain);

/// <summary>Vysázené PDF a poloha rámečku pečeti (strana od 1, obdélník v bodech PDF).</summary>
public sealed record RenderedPdf(byte[] Bytes, (int Page, PdfRectangle Rect)? SealArea, PdfRectangle? QrArea = null, int QrPage = 0);
