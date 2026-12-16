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
/// Rozvržení protokolu (jen syntetická data, sazba 0.10.0): bloky pod sebou v jednom sloupci s mezerou cca 8 mm, velký
/// počet videí plynule pokračuje se zopakovaným záhlavím tabulky a nic se neuřízne; na poslední straně dole QR (20 mm)
/// nad čarou zápatí a pečeť vpravo dole. Počet stran se neomezuje.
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
        return new HandoverSnapshot(3, "PRE-2026-000123", at,
            new SnapshotParty("Policie České republiky", "PČR"), new SnapshotParty("Magistrát města Chomutova", "MMCH"),
            fullProfile
                ? new SnapshotUser(Guid.NewGuid(), "pcr.ukazka", "Petr Ukázkový", "Obvodní oddělení Ukázkov (syntetické)", "000001", "+420 000 000 001", "pcr.ukazka@example.invalid")
                : new SnapshotUser(Guid.NewGuid(), "pcr.ukazka", "Petr Ukázkový", Phone: "+420 000 000 001"),
            new SnapshotCase(Guid.NewGuid(), "KRPU-000000-1/PŘ-2026-UKAZKA", "Nedovolené stání – syntetický ukázkový případ",
                "MODELOVÁ Osoba",
                "Syntetický popis: vozidlo stálo na vyhrazeném parkovišti bez oprávnění, záznam z kamer MKDS.", 2029, at.AddDays(-1), OffenseKind.Traffic,
                AppTime.ShredDateAfterYears(at, 3), "Modelová", "Osoba", new DateOnly(1990, 1, 1)),
            atts, ProtocolOptions.DefaultPurpose, "https://zaznamy.example.invalid/p/PRE-2026-000123");
    }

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
    public void Protokol_obsahuje_vsechny_udaje_bez_orezu(int videos)
    {
        var s = Snapshot(videos);
        var pdf = ProtocolPdf.Render(s, Branding, "verze 0.10.0 (ukazka)", logo);
        using var doc = PdfDocument.Open(pdf);
        var text = Text(doc);
        AssertNothingClipped(doc);

        Assert.DoesNotContain($"Číslo předání {s.HandoverNumber} ·", text);
        Assert.Contains(Pdf.Flat($"Číslo předání{s.HandoverNumber}"), Pdf.Flat(text));
        Assert.Equal(doc.NumberOfPages > 1, text.Contains("Počet stran"));
        // 0.10.0: datum skartace = datum odeslání + výchozí lhůta; přestupce „PŘÍJMENÍ Jméno“ a datum narození zvlášť.
        Assert.Contains(Pdf.Flat($"Datum skartace{AppTime.FormatDate(s.Case.ShredDate)}"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("PřestupceMODELOVÁ Osoba"), Pdf.Flat(text));
        Assert.Contains(Pdf.Flat("Datum narození1. 1. 1990"), Pdf.Flat(text));
        Assert.DoesNotContain("Rok skartace", text);
        Assert.Contains(Pdf.Flat($"Přílohy{PdfTextsVideos(videos)} ({AppTime.FormatSize(s.TotalBytes)}), seznam níže"), Pdf.Flat(text));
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
        Assert.Contains(Pdf.Flat("Detail předání v aplikaci"), Pdf.Flat(doc.GetPage(doc.NumberOfPages).Text));

        // Písmo čitelné: text těla min. 9 pt (menší jen SHA-256, zdroj/poznámka, zápatí a popisky QR a pečeti).
        foreach (var page in doc.GetPages())
        {
            var bodyWords = page.GetWords().Where(w => w.Text is "Přestupce" or "Prohlášení" or "Údaje");
            Assert.All(bodyWords, w => Assert.True(w.Letters[0].PointSize >= 9, $"{w.Text}: {w.Letters[0].PointSize} pt"));
            Assert.True(page.Letters.Min(l => l.PointSize) >= 7);
        }
    }

    /// <summary>
    /// Bloky pod sebou v jednom sloupci: nadpisy všech bloků začínají u levého okraje, jdou shora dolů a mezi koncem bloku
    /// a nadpisem dalšího je cca 8 mm.
    /// </summary>
    [Fact]
    public void Bloky_pod_sebou_v_jednom_sloupci_s_mezerou_8_mm()
    {
        var s = Snapshot(2);
        using var doc = PdfDocument.Open(ProtocolPdf.Render(s, Branding, "test", logo));
        var all = doc.GetPages().SelectMany(p => p.GetWords().Select(w => (Page: p.Number, Word: w))).ToList();
        string[] headings = ["Údaje o předání", "Předávající", "Údaje o případu", "Předané videozáznamy", "Prohlášení"];
        var found = headings.Select(h =>
        {
            var first = h.Split(' ')[0];
            var (page, word) = all.First(x => x.Word.Text == first && x.Word.Letters[0].PointSize > 10 && x.Word.Letters[0].PointSize < 11
                && (h == first || Pdf.Flat(string.Concat(all.Where(y => y.Page == x.Page && Math.Abs(y.Word.BoundingBox.Bottom - x.Word.BoundingBox.Bottom) < 1)
                    .OrderBy(y => y.Word.BoundingBox.Left).Select(y => y.Word.Text))).StartsWith(Pdf.Flat(h))));
            return (h, page, word);
        }).ToList();
        foreach (var (h, page, word) in found)
            Assert.True(Math.Abs(word.BoundingBox.Left - PdfLayout.Margin) < 1, $"{h}: nadpis není u levého okraje ({word.BoundingBox.Left:0.0})");
        for (var i = 1; i < found.Count; i++)
        {
            var (h, page, word) = found[i];
            var prev = found[i - 1];
            Assert.True(page > prev.page || word.BoundingBox.Top < prev.word.BoundingBox.Bottom, $"{h} není pod {prev.h}");
            if (page != prev.page) continue;
            // Nejnižší text předchozího bloku nad nadpisem (na téže straně) → mezera k hornímu okraji nadpisu.
            var lastAbove = all.Where(x => x.Page == page && x.Word.BoundingBox.Bottom > word.BoundingBox.Top)
                .Min(x => x.Word.BoundingBox.Bottom);
            var gapMm = (lastAbove - word.BoundingBox.Top) / PdfLayout.Mm;
            Assert.InRange(gapMm, 7.5, 11);
        }
    }

    private static string PdfTextsVideos(int n) => n switch { 1 => "1 videozáznam", >= 2 and <= 4 => $"{n} videozáznamy", _ => $"{n} videozáznamů" };

    [Fact]
    public void Logo_14_mm_pecet_70x25_mm_vpravo_dole_a_prazdna_pole_predavajiciho_vynechana()
    {
        var s = Snapshot(2, fullProfile: false);
        var layout = ProtocolPdf.Compose(s, Branding, "test", logo, 1);
        var seal = layout.SealArea!.Value;
        Assert.Equal(1, seal.Page);
        Assert.Equal(70 * PdfLayout.Mm, seal.Rect.Width, 1);
        Assert.Equal(25 * PdfLayout.Mm, seal.Rect.Height, 1);

        using var doc = PdfDocument.Open(layout.Build());
        var page = doc.GetPage(1);
        // Logo 14 mm vysoké.
        var img = Assert.Single(page.GetImages());
        Assert.Equal(14 * PdfLayout.Mm, img.Bounds.Height, 1);
        // Prázdný útvar, služební číslo a e-mail se nevypisují (ani jako „—“).
        var text = page.Text;
        Assert.DoesNotContain("Útvar", text);
        Assert.DoesNotContain("Služební číslo", text);
        Assert.DoesNotContain("E-mail", text);
        Assert.Contains("Telefon+420000000001", Pdf.Flat(text));
        // Údaje o předání a předávající pod sebou (žádné dva sloupce).
        var first = page.GetWords().First(w => w.Text == "Údaje");
        var second = page.GetWords().First(w => w.Text == "Předávající" && w.Letters[0].PointSize > 10);
        Assert.True(second.BoundingBox.Top < first.BoundingBox.Bottom);
        Assert.Equal(PdfLayout.Margin, second.BoundingBox.Left, 1);
    }

    /// <summary>Pečeť (prázdný rámeček i razítko) je vždy na stejném místě vpravo dole na poslední straně, nad zápatím.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(30, false)]
    [InlineData(30, true)]
    public void Pecet_vpravo_dole_na_posledni_strane_na_pevne_pozici(int videos, bool withStamp)
    {
        var s = Snapshot(videos, longNames: videos > 5);
        SealStamp? stamp = withStamp ? new("Syntetické město (testovací pečeť)", "Testovací pečeť", s.SubmittedAt) : null;
        var r = ProtocolPdf.RenderSealable(s, Branding, "test", logo, stamp);
        using var doc = PdfDocument.Open(r.Bytes);
        var seal = r.SealArea!.Value;
        Assert.Equal(doc.NumberOfPages, seal.Page);
        Assert.Equal(PdfLayout.SealRect, seal.Rect);
        Assert.Equal(PdfLayout.PageWidth - PdfLayout.Margin, seal.Rect.Right, 1);
        Assert.InRange(seal.Rect.Bottom, PdfLayout.Bottom - 18 + 4, PdfLayout.Bottom + 6);     // těsně nad linkou zápatí
        // Nic kromě obsahu rámečku do něj nezasahuje.
        var page = doc.GetPage(seal.Page);
        var inside = page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value) && Overlaps(l.GlyphRectangle, seal.Rect)).ToList();
        var expected = Pdf.Flat(withStamp ? "Elektronicky zapečetěno" : ProtocolPdf.SealLabel);
        Assert.StartsWith(expected, string.Concat(inside.Select(l => l.Value)));
        Assert.All(inside, l => Assert.True(l.GlyphRectangle.Left >= seal.Rect.Left && l.GlyphRectangle.Right <= seal.Rect.Right + 0.5));
        // Nad pásem QR/pečeti končí obsah; vedle pečeti je jen popisek QR (vlevo od rámečku, pod horní hranou QR).
        var qr = r.QrArea!.Value;
        var outside = page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value) && !Overlaps(l.GlyphRectangle, seal.Rect)
            && l.GlyphRectangle.Bottom > PdfLayout.Bottom);
        Assert.All(outside, l => Assert.True(l.GlyphRectangle.Bottom > seal.Rect.Top + 2
            || (l.GlyphRectangle.Right < seal.Rect.Left - 4 && l.GlyphRectangle.Left > qr.Right && l.GlyphRectangle.Top <= qr.Top + 2),
            $"„{l.Value}“ zasahuje do pásu pečeti"));
    }

    private static bool Overlaps(UglyToad.PdfPig.Core.PdfRectangle a, UglyToad.PdfPig.Core.PdfRectangle b) =>
        a.Left < b.Right && a.Right > b.Left && a.Bottom < b.Top && a.Top > b.Bottom;

    [Fact]
    public void Kdyz_obsah_dosahuje_do_pasu_pecete_prohlaseni_a_pecet_prejdou_na_novou_stranu()
    {
        var w = new PdfLayout();
        w.Space(w.CursorY - PdfLayout.SealRect.Top - 20 - PdfLayout.BlockGap);     // prohlášení (s mezerou 8 mm) se nevejde
        w.DeclarationAndSeal("Prohlášení", [new("Syntetické prohlášení přes celou šířku stránky.")], ProtocolPdf.SealLabel);
        Assert.Equal(2, w.PageCount);
        Assert.Equal((2, PdfLayout.SealRect), w.SealArea!.Value);

        var fits = new PdfLayout();
        fits.Space(fits.CursorY - PdfLayout.SealRect.Top - 60 - PdfLayout.BlockGap);
        fits.DeclarationAndSeal("Prohlášení", [new("Syntetické prohlášení přes celou šířku stránky.")], ProtocolPdf.SealLabel);
        Assert.Equal(1, fits.PageCount);
    }

    [Fact]
    public void Prohlaseni_a_prilohy_pres_celou_sirku_hodnoty_bez_tucneho_pisma()
    {
        var s = Snapshot(3);
        using var doc = PdfDocument.Open(ProtocolPdf.Render(s, Branding, "test", logo));
        var words = doc.GetPage(1).GetWords().ToList();
        var lastWords = doc.GetPage(doc.NumberOfPages).GetWords().ToList();
        var allWords = doc.GetPages().SelectMany(p => p.GetWords()).ToList();
        static bool IsBold(Word w) => w.Letters[0].FontName?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true;

        // Prohlášení (poslední strana): text sahá přes levou hranu rámečku pečeti (celá šířka).
        var decl = lastWords.Single(w => w.Text == "Prohlášení");
        var below = lastWords.Where(w => w.BoundingBox.Top < decl.BoundingBox.Bottom && w.BoundingBox.Bottom > PdfLayout.SealRect.Top).ToList();
        Assert.Contains(below, w => w.BoundingBox.Right > PdfLayout.SealRect.Left + 20);

        // Přílohy: v údajích o předání, od levého okraje, hodnota v pravé části celé šířky.
        var prilohy = words.Single(w => w.Text == "Přílohy");
        Assert.Equal(PdfLayout.Margin, prilohy.BoundingBox.Left, 1);
        Assert.True(prilohy.BoundingBox.Bottom > words.Single(w => w.Text == "Telefon").BoundingBox.Top);

        // Hodnoty běžným řezem, tučně jen titulek a nadpisy sekcí.
        foreach (var value in new[] { "PRE-2026-000123", "Ukázkový", "KRPU-000000-1/PŘ-2026-UKAZKA", "2029", "MODELOVÁ", "kamera_01_krizovatka_2026-07-01_0830.mp4", "Obvodní" })
            Assert.All(allWords.Where(w => w.Text.Contains(value) && w.BoundingBox.Bottom > PdfLayout.Bottom), w => Assert.False(IsBold(w), $"{w.Text} je tučně"));
        foreach (var heading in new[] { "Předávací", "Údaje", "Předávající", "Předané", "Prohlášení" })
            Assert.Contains(allWords, w => w.Text == heading && IsBold(w));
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
        var pagesWithRows = doc.GetPages().Where(p => s.Attachments.Any(a => Pdf.Flat(p.Text).Contains(a.Sha256))).ToList();
        Assert.True(pagesWithRows.Count > 1);
        Assert.All(pagesWithRows, p => Assert.Contains("Název souboru a SHA-256", p.Text));
        // Pečeť i prohlášení na poslední straně, zápatí s číslováním na každé.
        Assert.Contains(ProtocolPdf.SealLabel, doc.GetPage(doc.NumberOfPages).Text);
        Assert.Contains("Prohlášení", doc.GetPage(doc.NumberOfPages).Text);
        foreach (var p in doc.GetPages()) Assert.Contains($"strana {p.Number} / {doc.NumberOfPages}", p.Text);
    }

    /// <summary>QR 20 × 20 mm na poslední straně vlevo dole nad čarou zápatí, vedle pečeti; v hlavičce QR není.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(30)]
    public void QR_20_mm_nad_carou_zapati_posledni_strany_a_pecet_vpravo(int videos)
    {
        var s = Snapshot(videos, longNames: videos > 5);
        var r = ProtocolPdf.RenderSealable(s, Branding, "test", logo, null);
        using var doc = PdfDocument.Open(r.Bytes);
        var qr = r.QrArea!.Value;
        Assert.Equal(doc.NumberOfPages, r.QrPage);
        Assert.InRange(qr.Width / PdfLayout.Mm, 20, 20.6);
        Assert.Equal(qr.Width, qr.Height, 3);
        Assert.Equal(PdfLayout.Margin, qr.Left, 1);
        var footerLine = PdfLayout.Bottom - 18;
        Assert.True(qr.Bottom > footerLine + 4, "QR musí být nad čarou zápatí");
        Assert.True(qr.Right < r.SealArea!.Value.Rect.Left, "QR vlevo od pečeti");
        Assert.True(qr.Bottom >= r.SealArea.Value.Rect.Bottom - 0.5);
        // Nad QR už jen obsah (prohlášení končí nad horní hranou QR i pečeti).
        var decl = doc.GetPage(r.QrPage).GetWords().Single(w => w.Text == "Prohlášení");
        Assert.True(decl.BoundingBox.Bottom > qr.Top);
    }

    [Fact]
    public void Snimek_schematu_1_se_vykresli_bez_novych_casti()
    {
        var s = Snapshot(2) with { Schema = 1, Purpose = null };
        s = s with { SubmittedBy = new SnapshotUser(s.SubmittedBy.Id, "pcr.ukazka", "Petr Ukázkový"), Attachments = s.Attachments.Select(a => a with { DurationSeconds = null, RecordedAt = null, RecordingSource = null, Note = null }).ToList() };
        using var doc = PdfDocument.Open(ProtocolPdf.Render(s, Branding, "test"));
        var text = Text(doc);
        Assert.DoesNotContain("Účel a právní základ", text);
        Assert.DoesNotContain("Útvar", text);
    }

    /// <summary>Snímek schématu 2 (předání do 0.9.x): přestupce jedním textem tak, jak byl předán.</summary>
    [Fact]
    public void Snimek_schematu_2_ukazuje_prestupce_puvodnim_textem()
    {
        var s = Snapshot(1);
        s = s with { Schema = 2, Case = s.Case with { OffenderInfo = "Modelová osoba A (syntetická)", OffenderSurname = null, OffenderGivenName = null, OffenderBirthDate = null } };
        using var doc = PdfDocument.Open(ProtocolPdf.Render(s, Branding, "test"));
        var text = Pdf.Flat(Text(doc));
        Assert.Contains(Pdf.Flat("PřestupceModelová osoba A (syntetická)"), text);
        Assert.DoesNotContain(Pdf.Flat("Datum narození"), text);
    }

    /// <summary>Ukázková PDF do docs/ukazky (jen s UKAZKY_OUT): běžný protokol.</summary>
    [Fact]
    public void Ukazkova_PDF()
    {
        var s = Snapshot(3);
        Save("ukazka-predavaci-protokol.pdf", ProtocolPdf.Render(s, Branding, $"verze {AppVersion.Version}", logo));
    }

    /// <summary>
    /// Zapečetěná ukázka (syntetický self-signed certifikát „Syntetické město (testovací pečeť)“): protokol PAdES-B-T s razítkem
    /// testovací TSA. Ověření: scripts/verify-seal.sh docs/ukazky/*zapecetene*.pdf.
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
    }
}
