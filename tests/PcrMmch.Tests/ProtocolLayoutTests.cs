using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PcrMmch.Tests;

public static class Pdf
{
    /// <summary>Text bez bílých znaků – zalomení řádku v PDF mezeru z extrahovaného textu vypustí.</summary>
    public static string Flat(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
}

/// <summary>
/// Rozvržení protokolu a potvrzení (jen syntetická data): běžný případ (do 5 videí, úplný profil, účel, popis, údaje
/// o záznamech) se vejde na jednu A4, velký počet videí plynule pokračuje se zopakovaným záhlavím tabulky a nic se neuřízne.
/// Ukázková PDF: proměnná UKAZKY_OUT=adresář → test je uloží (docs/ukazky).
/// </summary>
public class ProtocolLayoutTests : IDisposable
{
    private readonly string logo = Path.Combine(Path.GetTempPath(), "pcrmmch-layout-logo-" + Guid.NewGuid().ToString("N") + ".png");
    private static readonly BrandingOptions Branding = new();

    public ProtocolLayoutTests() => File.WriteAllBytes(logo, SyntheticMedia.Png(90, 110));
    public void Dispose() => File.Delete(logo);

    /// <param name="longNames">Dlouhé názvy souborů (zalomí se) – pro test přelití; běžný případ má názvy typu kamera_01_….mp4.</param>
    public static HandoverSnapshot Snapshot(int videos, bool fullProfile = true, bool longNames = false)
    {
        var at = new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.Zero);
        var atts = Enumerable.Range(1, videos).Select(i => new SnapshotAttachment(
            Guid.NewGuid(), longNames ? $"ukazka_kamera_{i:00}_krizovatka_Ukazkova_Vzorova_2026-07-01_zaznam_cely_den.mp4" : $"kamera_{i:00}_krizovatka_2026-07-01_0830.mp4", 24L * 1024 * 1024 * i + 12345,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(i))), "video/mp4", at.AddMinutes(-i),
            DurationSeconds: 245 + i, DurationManual: i % 3 == 0, RecordedAt: new DateTimeOffset(2026, 7, 1, 8, 30 + i % 30, 0, TimeSpan.Zero),
            RecordingSource: $"Syntetická kamera {i}, Ukázková ulice", Note: i % 2 == 0 ? "Syntetická poznámka k záznamu" : null)).ToList();
        return new HandoverSnapshot(2, "PRE-2026-000123", at,
            new SnapshotParty("Policie České republiky", "PČR"), new SnapshotParty("Magistrát města Chomutova", "MMCH"),
            fullProfile
                ? new SnapshotUser(Guid.NewGuid(), "pcr.ukazka", "Petr Ukázkový", "Obvodní oddělení Ukázkov (syntetické)", "000001", "+420 000 000 001", "pcr.ukazka@example.invalid")
                : new SnapshotUser(Guid.NewGuid(), "pcr.ukazka", "Petr Ukázkový", Phone: "+420 000 000 001"),
            new SnapshotCase(Guid.NewGuid(), "KRPU-000000-1/PŘ-2026-UKAZKA", "Nedovolené stání – syntetický ukázkový případ",
                "Modelová osoba A, nar. 1. 1. 1990, Ukázková 1, Vzorov (syntetická data)",
                "Syntetický popis: vozidlo stálo na vyhrazeném parkovišti bez oprávnění, záznam z kamer MKDS.", 2031, at.AddDays(-1), OffenseKind.Traffic),
            atts, ProtocolOptions.DefaultPurpose, "https://zaznamy.example.invalid/Mmch/Cases/00000000-0000-4000-8000-000000000123");
    }

    private static ReceiptData Receipt(HandoverSnapshot s) => new(s.HandoverNumber, s.Case.CaseNumber, s.Sender, s.Recipient, s.SubmittedAt,
        s.SubmittedAt.AddHours(2), "Eva Vzorová", "mmch.ukazka", "ESPIS-UKAZKA-0001", new string('a', 64), s.Attachments.Count, s.TotalBytes, s.DetailUrl);

    private static string Text(PdfDocument doc) => string.Concat(doc.GetPages().Select(p => p.Text));

    /// <summary>Žádný znak mimo stránku ani v okrajích (nic se neuřízlo).</summary>
    private static void AssertNothingClipped(PdfDocument doc)
    {
        foreach (var page in doc.GetPages())
            Assert.All(page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)), l =>
            {
                Assert.InRange(l.GlyphRectangle.Left, PdfLayout.Margin - 1, PdfLayout.PageWidth - PdfLayout.Margin + 1);
                Assert.InRange(l.GlyphRectangle.Bottom, 12, PdfLayout.PageHeight - 20);
            });
    }

    private void Save(string name, byte[] pdf)
    {
        if (Environment.GetEnvironmentVariable("UKAZKY_OUT") is { Length: > 0 } dir)
            File.WriteAllBytes(Path.Combine(dir, name), pdf);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Bezny_pripad_protokolu_je_na_jedne_strane(int videos)
    {
        var s = Snapshot(videos);
        var pdf = ProtocolPdf.Render(s, Branding, "verze 0.8.0 (ukazka)", logo);
        using var doc = PdfDocument.Open(pdf);
        Assert.Equal(1, doc.NumberOfPages);
        var text = Text(doc);
        AssertNothingClipped(doc);

        // 2) číslo a datum předání bez podnadpisu, jen v tabulce (a v QR popisku a zápatí).
        Assert.DoesNotContain($"Číslo předání {s.HandoverNumber} ·", text);
        Assert.Contains(Pdf.Flat($"Číslo předání{s.HandoverNumber}"), Pdf.Flat(text));
        // 4) Počet stran jen u vícestránkového, zkrácené přílohy.
        Assert.DoesNotContain("Počet stran", text);
        Assert.Contains(Pdf.Flat($"Přílohy{PdfTextsVideos(videos)} ({AppTime.FormatSize(s.TotalBytes)}), seznam níže"), Pdf.Flat(text));
        // 6) tabulka videí
        Assert.Contains("Název souboru a SHA-256", text);
        foreach (var a in s.Attachments)
        {
            Assert.Contains(a.Sha256, Pdf.Flat(text));
            Assert.Contains(AppTime.FormatSize(a.SizeBytes), text);
        }
        Assert.Contains("4:06", text);
        Assert.Contains(Pdf.Flat("Zdroj: Syntetická kamera 1, Ukázková ulice"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("Obvodní oddělení Ukázkov (syntetické)"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("Účel a právní základ"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("zákona č. 250/2016 Sb."), Pdf.Flat(text));
        Assert.Contains(ProtocolPdf.SealLabel, text);

        // 5) písmo čitelné: text těla min. 9 pt (menší jen SHA-256, zdroj/poznámka, zápatí a popisky QR a pečeti).
        var page = doc.GetPage(1);
        var bodyWords = page.GetWords().Where(w => w.Text is "Přestupce" or "Prohlášení" or "Rok" or "Údaje");
        Assert.All(bodyWords, w => Assert.True(w.Letters[0].PointSize >= 9, $"{w.Text}: {w.Letters[0].PointSize} pt"));
        Assert.True(page.Letters.Min(l => l.PointSize) >= 7);
    }

    private static string PdfTextsVideos(int n) => n switch { 1 => "1 videozáznam", >= 2 and <= 4 => $"{n} videozáznamy", _ => $"{n} videozáznamů" };

    [Fact]
    public void Logo_14_mm_pecet_70x25_mm_vedle_prohlaseni_a_prazdna_pole_predavajiciho_vynechana()
    {
        var s = Snapshot(2, fullProfile: false);
        var layout = ProtocolPdf.Compose(s, Branding, "test", logo, 1);
        var seal = layout.SealArea!.Value;
        Assert.Equal(1, seal.Page);
        Assert.Equal(70 * PdfLayout.Mm, seal.Rect.Width, 1);
        Assert.Equal(25 * PdfLayout.Mm, seal.Rect.Height, 1);

        using var doc = PdfDocument.Open(layout.Build());
        var page = doc.GetPage(1);
        // Pečeť vpravo vedle nadpisu Prohlášení (ne pod ním).
        var heading = page.GetWords().Single(w => w.Text == "Prohlášení");
        Assert.InRange(heading.BoundingBox.Bottom, seal.Rect.Bottom, seal.Rect.Top + 4);
        Assert.True(heading.BoundingBox.Right < seal.Rect.Left);
        // Logo 14 mm vysoké.
        var img = Assert.Single(page.GetImages());
        Assert.Equal(14 * PdfLayout.Mm, img.Bounds.Height, 1);
        // Prázdný útvar, služební číslo a e-mail se nevypisují (ani jako „—“).
        var text = page.Text;
        Assert.DoesNotContain("Útvar", text);
        Assert.DoesNotContain("Služební číslo", text);
        Assert.DoesNotContain("E-mail", text);
        Assert.Contains("Telefon+420000000001", Pdf.Flat(text));
        // Údaje o předání a předávající vedle sebe.
        var left = page.GetWords().First(w => w.Text == "Údaje");
        var right = page.GetWords().First(w => w.Text == "Předávající" && w.Letters[0].PointSize > 10);
        Assert.Equal(left.BoundingBox.Bottom, right.BoundingBox.Bottom, 1);
        Assert.True(right.BoundingBox.Left > PdfLayout.PageWidth / 2 - 10);
    }

    [Fact]
    public void Tricet_videi_pokracuje_na_dalsich_stranach_se_zopakovanym_zahlavim_bez_orezu()
    {
        var s = Snapshot(30, longNames: true);
        var pdf = ProtocolPdf.Render(s, Branding, "test", logo);
        Save("ukazka-predavaci-protokol-30-videi.pdf", pdf);
        using var doc = PdfDocument.Open(pdf);
        Assert.True(doc.NumberOfPages > 1);
        AssertNothingClipped(doc);
        var text = Text(doc);
        Assert.Contains(Pdf.Flat($"Počet stran{doc.NumberOfPages}"), Pdf.Flat(text));
        foreach (var a in s.Attachments)
        {
            Assert.Contains(a.OriginalFileName, Pdf.Flat(text));    // název se může zalomit
            Assert.Contains(a.Sha256, Pdf.Flat(text));
        }
        for (var i = 1; i <= 30; i++) Assert.Contains($"{i}.", text);
        // Každá strana s řádky tabulky začíná zopakovaným záhlavím.
        var pagesWithRows = doc.GetPages().Where(p => p.Text.Contains("SHA-256:")).ToList();
        Assert.True(pagesWithRows.Count > 1);
        Assert.All(pagesWithRows, p => Assert.Contains("Název souboru a SHA-256", p.Text));
        // Pečeť i prohlášení na poslední straně, zápatí s číslováním na každé.
        Assert.Contains(ProtocolPdf.SealLabel, doc.GetPage(doc.NumberOfPages).Text);
        foreach (var p in doc.GetPages()) Assert.Contains($"strana {p.Number} / {doc.NumberOfPages}", p.Text);
    }

    [Fact]
    public void Potvrzeni_o_prevzeti_je_na_jedne_strane_s_peceti_vedle_prohlaseni()
    {
        var s = Snapshot(5);
        var pdf = ReceiptPdf.Render(Receipt(s), Branding, "test", logo);
        using var doc = PdfDocument.Open(pdf);
        Assert.Equal(1, doc.NumberOfPages);
        AssertNothingClipped(doc);
        var text = doc.GetPage(1).Text;
        Assert.DoesNotContain("Počet stran", text);
        Assert.DoesNotContain($"K předání {s.HandoverNumber} ·", text);
        Assert.Contains(Pdf.Flat($"SHA-256 protokolu{AppTime.GroupHash(new string('a', 64))}"), Pdf.Flat(text));
        Assert.Contains(ProtocolPdf.SealLabel, text);
        Assert.DoesNotContain(s.Case.OffenderInfo, text);
    }

    [Fact]
    public void Snimek_schematu_1_se_vykresli_bez_novych_casti()
    {
        var s = Snapshot(2) with { Schema = 1, Purpose = null };
        s = s with { SubmittedBy = new SnapshotUser(s.SubmittedBy.Id, "pcr.ukazka", "Petr Ukázkový"), Attachments = s.Attachments.Select(a => a with { DurationSeconds = null, RecordedAt = null, RecordingSource = null, Note = null }).ToList() };
        using var doc = PdfDocument.Open(ProtocolPdf.Render(s, Branding, "test"));
        var text = Text(doc);
        Assert.Equal(1, doc.NumberOfPages);
        Assert.DoesNotContain("Účel a právní základ", text);
        Assert.DoesNotContain("Útvar", text);
    }

    /// <summary>Ukázková PDF do docs/ukazky (jen s UKAZKY_OUT): běžný protokol a potvrzení.</summary>
    [Fact]
    public void Ukazkova_PDF()
    {
        var s = Snapshot(3);
        Save("ukazka-predavaci-protokol.pdf", ProtocolPdf.Render(s, Branding, $"verze {AppVersion.Version}", logo));
        Save("ukazka-potvrzeni-o-prevzeti.pdf", ReceiptPdf.Render(Receipt(s), Branding, $"verze {AppVersion.Version}", logo));
    }

    /// <summary>
    /// Zapečetěné ukázky (syntetický self-signed certifikát „Syntetické město (testovací pečeť)“): protokol PAdES-B-T s razítkem
    /// testovací TSA a potvrzení PAdES-B-B. Ověření: scripts/verify-seal.sh docs/ukazky/*zapecetene*.pdf.
    /// </summary>
    [Fact]
    public async Task Ukazkova_zapecetena_PDF()
    {
        using var cert = TestCerts.SelfSigned();
        using var tsaCert = TestCerts.SelfSigned("Testovací TSA", timestamping: true);
        var tsa = new FakeTsa(tsaCert);
        var s = Snapshot(3);
        var at = s.SubmittedAt;
        var stamp = new SealStamp(SealService.Organization(cert), "Testovací pečeť PČR-MMCH", at);
        var version = $"verze {AppVersion.Version}";

        var protocol = ProtocolPdf.RenderSealable(s, Branding, version, logo, stamp);
        var sealedProtocol = await PdfSealer.SealAsync(protocol.Bytes, protocol.SealArea!.Value.Page, protocol.SealArea.Value.Rect, cert, [], at,
            $"Předávací protokol {s.HandoverNumber}", (q, _) => Task.FromResult(tsa.Respond(q)), default);
        SealCheck.Verify(sealedProtocol);
        Save("ukazka-predavaci-protokol-zapeceteny.pdf", sealedProtocol);

        var receipt = ReceiptPdf.RenderSealable(Receipt(s), Branding, version, logo, stamp with { At = at.AddHours(2) });
        var sealedReceipt = await PdfSealer.SealAsync(receipt.Bytes, receipt.SealArea!.Value.Page, receipt.SealArea.Value.Rect, cert, [], at.AddHours(2),
            $"Potvrzení o převzetí {s.HandoverNumber}", null, default);
        SealCheck.Verify(sealedReceipt);
        Save("ukazka-potvrzeni-o-prevzeti-zapecetene.pdf", sealedReceipt);
    }
}
