using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig.Core;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>Údaje viditelného razítka pečeti (vykreslí se do vyhrazeného rámečku při sazbě PDF).</summary>
public sealed record SealStamp(string Organization, string CommonName, DateTimeOffset At);

/// <summary>
/// Elektronická pečeť PAdES (ETSI EN 319 142-1) bez knihoven třetích stran: k PDF ze sazby (PdfPig – klasická xref tabulka,
/// nekomprimované slovníky) se připojí inkrementální aktualizace s podpisovým polem v rámečku pečeti a slovníkem /Sig
/// (SubFilter ETSI.CAdES.detached). Podpis CMS: SHA-256, atribut ESS signing-certificate-v2, bez signing-time (B-B);
/// volitelně časové razítko RFC 3161 nad hodnotou podpisu jako nepodepsaný atribut (B-T).
/// </summary>
public static partial class PdfSealer
{
    /// <summary>Místo pro podpis CMS (bajty); hexadecimálně dvojnásobek. Stačí na řetězec certifikátů i časové razítko.</summary>
    public const int SignatureCapacity = 24 * 1024;
    private const string ByteRangePlaceholder = "/ByteRange [0 0000000000 0000000000 0000000000]";
    private static readonly Encoding Latin1 = Encoding.Latin1;

    public static readonly Oid IdData = new("1.2.840.113549.1.7.1");
    public static readonly Oid Sha256Oid = new("2.16.840.1.101.3.4.2.1");
    public const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";
    public const string SignatureTimeStampOid = "1.2.840.113549.1.9.16.2.14";
    public const string SigningTimeOid = "1.2.840.113549.1.9.5";

    /// <summary>Časové razítko: dostane hodnotu podpisu (request), vrátí odpověď TSA (DER TimeStampResp).</summary>
    public delegate Task<byte[]> TimestampClient(byte[] timeStampQuery, CancellationToken ct);

    public static async Task<byte[]> SealAsync(byte[] pdf, int page, PdfRectangle rect, X509Certificate2 cert, IReadOnlyList<X509Certificate2> chain,
        DateTimeOffset at, string reason, TimestampClient? tsa, CancellationToken ct)
    {
        var doc = Latin1.GetString(pdf);
        var trailer = ParseTrailer(doc);
        var offsets = ParseXref(doc, trailer.StartXref);
        string Obj(int n) => ObjectText(doc, offsets, n);

        var catalog = Obj(trailer.Root);
        if (catalog.Contains("/AcroForm")) throw new NotSupportedException("PDF už obsahuje formulář (AcroForm).");
        var pages = FlattenPages(Obj, Ref(catalog, "Pages"));
        if (page < 1 || page > pages.Count) throw new ArgumentOutOfRangeException(nameof(page));
        var pageNo = pages[page - 1];
        var pageDict = Obj(pageNo);
        if (pageDict.Contains("/Annots")) throw new NotSupportedException("Strana už obsahuje anotace.");

        int sigNo = trailer.Size, widgetNo = trailer.Size + 1, apNo = trailer.Size + 2;
        var sb = new StringBuilder();
        var newOffsets = new SortedDictionary<int, long>();
        var baseLen = pdf.Length + (doc.EndsWith('\n') ? 0 : 1);
        if (!doc.EndsWith('\n')) sb.Append('\n');
        void Add(int n, string body)
        {
            newOffsets[n] = baseLen + Latin1.GetByteCount(sb.ToString());
            sb.Append(n).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }

        var contentsPlaceholder = "<" + new string('0', SignatureCapacity * 2) + ">";
        Add(sigNo, "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached " + ByteRangePlaceholder +
            " /Contents " + contentsPlaceholder + $" /M {PdfDate(at)} /Reason {PdfText(reason)} /Name {PdfText(cert.GetNameInfo(X509NameType.SimpleName, false))} >>");
        var r = string.Create(CultureInfo.InvariantCulture, $"{rect.Left:0.##} {rect.Bottom:0.##} {rect.Right:0.##} {rect.Top:0.##}");
        // Vzhled pole: obsah razítka je v obsahu strany (vykreslen při sazbě), pole nese tenký rámeček.
        var ap = string.Create(CultureInfo.InvariantCulture, $"q 0.35 0.45 0.6 RG 0.8 w 0.4 0.4 {rect.Width - 0.8:0.##} {rect.Height - 0.8:0.##} re S Q");
        Add(widgetNo, $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (Pecet) /F 132 /Rect [{r}] /P {pageNo} 0 R /V {sigNo} 0 R /AP << /N {apNo} 0 R >> >>");
        Add(apNo, string.Create(CultureInfo.InvariantCulture, $"<< /Type /XObject /Subtype /Form /BBox [0 0 {rect.Width:0.##} {rect.Height:0.##}] /Resources << >> /Length {ap.Length} >>\nstream\n{ap}\nendstream"));
        Add(pageNo, InsertBeforeEnd(pageDict, $" /Annots [{widgetNo} 0 R]"));
        Add(trailer.Root, InsertBeforeEnd(catalog, $" /AcroForm << /Fields [{widgetNo} 0 R] /SigFlags 3 >>"));

        var xrefOffset = baseLen + Latin1.GetByteCount(sb.ToString());
        sb.Append("xref\n");
        foreach (var (n, off) in newOffsets)
            sb.Append(n).Append(" 1\n").Append(off.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n\r\n");
        sb.Append($"trailer\n<< /Size {apNo + 1} /Root {trailer.Root} 0 R");
        if (trailer.Info is { } info) sb.Append($" /Info {info} 0 R");
        if (trailer.Id is { } id) sb.Append($" /ID {id}");
        sb.Append($" /Prev {trailer.StartXref} >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        var update = Latin1.GetBytes(sb.ToString());
        var result = new byte[baseLen + update.Length];
        pdf.CopyTo(result, 0);
        if (baseLen > pdf.Length) result[pdf.Length] = (byte)'\n';
        update.CopyTo(result, baseLen);

        // ByteRange: vše kromě hodnoty /Contents (včetně < >).
        var text = Latin1.GetString(result);
        var contentsStart = text.IndexOf(contentsPlaceholder, baseLen, StringComparison.Ordinal);
        var contentsEnd = contentsStart + contentsPlaceholder.Length;
        var byteRange = $"/ByteRange [0 {contentsStart} {contentsEnd} {result.Length - contentsEnd}]";
        var brPos = text.IndexOf(ByteRangePlaceholder, baseLen, StringComparison.Ordinal);
        Latin1.GetBytes(byteRange.PadRight(ByteRangePlaceholder.Length)).CopyTo(result, brPos);

        var signed = new byte[contentsStart + (result.Length - contentsEnd)];
        Buffer.BlockCopy(result, 0, signed, 0, contentsStart);
        Buffer.BlockCopy(result, contentsEnd, signed, contentsStart, result.Length - contentsEnd);

        var cms = await SignAsync(signed, cert, chain, tsa, ct);
        if (cms.Length > SignatureCapacity) throw new InvalidOperationException($"Podpis ({cms.Length} B) se nevejde do vyhrazeného místa.");
        Latin1.GetBytes(Convert.ToHexString(cms)).CopyTo(result, contentsStart + 1);
        return result;
    }

    /// <summary>CMS (CAdES) podpis nad obsahem ByteRange: SHA-256, signing-certificate-v2, bez signing-time; volitelně razítko.</summary>
    public static async Task<byte[]> SignAsync(byte[] data, X509Certificate2 cert, IReadOnlyList<X509Certificate2> chain, TimestampClient? tsa, CancellationToken ct)
    {
        var cms = new SignedCms(new ContentInfo(IdData, data), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, cert)
        {
            DigestAlgorithm = Sha256Oid,
            IncludeOption = X509IncludeOption.EndCertOnly,
        };
        foreach (var c in chain) signer.Certificates.Add(c);
        signer.SignedAttributes.Add(new AsnEncodedData(SigningCertificateV2Oid, SigningCertificateV2(cert)));
        cms.ComputeSignature(signer, silent: true);

        if (tsa is not null)
        {
            var si = cms.SignerInfos[0];
            var request = Rfc3161TimestampRequest.CreateFromSignerInfo(si, HashAlgorithmName.SHA256,
                requestSignerCertificates: true, nonce: RandomNumberGenerator.GetBytes(8));
            var response = await tsa(request.Encode(), ct);
            var token = request.ProcessResponse(response, out _);
            si.AddUnsignedAttribute(new AsnEncodedData(SignatureTimeStampOid, token.AsSignedCms().Encode()));
        }
        return cms.Encode();
    }

    /// <summary>ESS SigningCertificateV2 (RFC 5035) s otiskem SHA-256 a IssuerSerial.</summary>
    public static byte[] SigningCertificateV2(X509Certificate2 cert)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())                 // SigningCertificateV2
        using (w.PushSequence())                 // certs
        using (w.PushSequence())                 // ESSCertIDv2 (hashAlgorithm = výchozí SHA-256, vynechán)
        {
            w.WriteOctetString(SHA256.HashData(cert.RawData));
            using (w.PushSequence())             // IssuerSerial
            {
                using (w.PushSequence())         // GeneralNames
                using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
                    w.WriteEncodedValue(cert.IssuerName.RawData);
                w.WriteInteger(cert.SerialNumberBytes.Span);
            }
        }
        return w.Encode();
    }

    // --- Čtení struktury PDF ze sazby ----------------------------------------------------------------

    private sealed record Trailer(int Size, int Root, int? Info, string? Id, long StartXref);

    private static Trailer ParseTrailer(string doc)
    {
        var sx = doc.LastIndexOf("startxref", StringComparison.Ordinal);
        var t = doc.LastIndexOf("trailer", StringComparison.Ordinal);
        if (sx < 0 || t < 0 || t > sx) throw new NotSupportedException("PDF bez klasické xref tabulky.");
        var dict = doc[t..sx];
        var start = long.Parse(Num().Match(doc, sx + 9).Value, CultureInfo.InvariantCulture);
        var id = IdRx().Match(dict);
        return new Trailer(Int(dict, "Size"), Ref(dict, "Root"), RefOrNull(dict, "Info"), id.Success ? id.Groups[1].Value : null, start);
    }

    private static Dictionary<int, long> ParseXref(string doc, long startXref)
    {
        if (string.CompareOrdinal(doc, (int)startXref, "xref", 0, 4) != 0) throw new NotSupportedException("Nepodporovaná xref tabulka.");
        var result = new Dictionary<int, long>();
        var pos = (int)startXref + 4;
        var lines = doc[pos..doc.IndexOf("trailer", pos, StringComparison.Ordinal)].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var i = 0;
        while (i < lines.Length)
        {
            var head = lines[i++].Split(' ');
            int first = int.Parse(head[0], CultureInfo.InvariantCulture), count = int.Parse(head[1], CultureInfo.InvariantCulture);
            for (var k = 0; k < count; k++, i++)
            {
                var e = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (e[2] == "n") result[first + k] = long.Parse(e[0], CultureInfo.InvariantCulture);
            }
        }
        return result;
    }

    private static string ObjectText(string doc, Dictionary<int, long> offsets, int n)
    {
        if (!offsets.TryGetValue(n, out var off)) throw new NotSupportedException($"Objekt {n} chybí v xref.");
        var head = $"{n} 0 obj";
        var start = doc.IndexOf(head, (int)off, StringComparison.Ordinal);
        if (start != (int)off) throw new NotSupportedException($"Objekt {n} není na offsetu z xref.");
        start += head.Length;
        var end = doc.IndexOf("endobj", start, StringComparison.Ordinal);
        var body = doc[start..end].Trim();
        if (!body.StartsWith("<<") || !body.EndsWith(">>") || body.Contains("stream")) throw new NotSupportedException($"Objekt {n} není prostý slovník.");
        return body;
    }

    private static List<int> FlattenPages(Func<int, string> obj, int node)
    {
        var dict = obj(node);
        if (!dict.Contains("/Type /Pages") && !dict.Contains("/Type/Pages")) return [node];
        var kids = KidsRx().Match(dict);
        if (!kids.Success) throw new NotSupportedException("Strom stran bez /Kids.");
        return RefRx().Matches(kids.Groups[1].Value).SelectMany(m => FlattenPages(obj, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))).ToList();
    }

    private static string InsertBeforeEnd(string dict, string entries) => dict[..^2].TrimEnd() + entries + " >>";
    private static int Int(string dict, string key) => int.Parse(new Regex($@"/{key}\s+(\d+)").Match(dict).Groups[1].Value, CultureInfo.InvariantCulture);
    private static int? RefOrNull(string dict, string key) => new Regex($@"/{key}\s+(\d+)\s+0\s+R").Match(dict) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    private static int Ref(string dict, string key) => RefOrNull(dict, key) ?? throw new NotSupportedException($"Chybí /{key}.");

    [GeneratedRegex(@"\d+")] private static partial Regex Num();
    [GeneratedRegex(@"/ID\s*(\[[^\]]*\])")] private static partial Regex IdRx();
    [GeneratedRegex(@"/Kids\s*\[([^\]]*)\]")] private static partial Regex KidsRx();
    [GeneratedRegex(@"(\d+)\s+0\s+R")] private static partial Regex RefRx();

    /// <summary>Datum PDF: D:YYYYMMDDHHmmSS+HH'mm' v pražském čase.</summary>
    public static string PdfDate(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, Infrastructure.AppTime.Zone);
        var o = local.Offset;
        return $"(D:{local:yyyyMMddHHmmss}{(o < TimeSpan.Zero ? '-' : '+')}{Math.Abs(o.Hours):00}'{Math.Abs(o.Minutes):00}')";
    }

    /// <summary>Textový řetězec PDF v UTF-16BE (hexadecimálně, s BOM) – bezpečné pro diakritiku i závorky.</summary>
    public static string PdfText(string s) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(s)) + ">";
}
