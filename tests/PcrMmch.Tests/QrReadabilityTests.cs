using Docnet.Core;
using Docnet.Core.Models;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Handovers;
using ZXing;
using ZXing.Common;

namespace PcrMmch.Tests;

/// <summary>
/// Čitelnost QR kódu v PDF: dokument se vykreslí rastrově (PDFium) při 150 dpi a kód se dekóduje (ZXing) –
/// obdoba tisku a focení telefonem. Ověřuje se i velikost symbolu (min. 30 mm), tichá zóna a korekce chyb M.
/// </summary>
public class QrReadabilityTests
{
    private const int Dpi = 150;
    private static readonly BrandingOptions Branding = new();

    /// <summary>Strana 1 jako šedotónový obraz (průhledné pozadí → bílé).</summary>
    public static (byte[] Gray, int Width, int Height) Raster(byte[] pdf, int dpi = Dpi)
    {
        using var reader = DocLib.Instance.GetDocReader(pdf, new PageDimensions(dpi / 72.0));
        using var page = reader.GetPageReader(0);
        var bgra = page.GetImage();
        int w = page.GetPageWidth(), h = page.GetPageHeight();
        var gray = new byte[w * h];
        for (var i = 0; i < gray.Length; i++)
        {
            int b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2], a = bgra[i * 4 + 3];
            var lum = (r * 299 + g * 587 + b * 114) / 1000;
            gray[i] = (byte)((lum * a + 255 * (255 - a)) / 255);
        }
        return (gray, w, h);
    }

    public static Result? Decode(byte[] pdf, int dpi = Dpi)
    {
        var (gray, w, h) = Raster(pdf, dpi);
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = false,
            Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = false, PureBarcode = false },
        };
        return reader.Decode(new RGBLuminanceSource(gray, w, h, RGBLuminanceSource.BitmapFormat.Gray8));
    }

    [Fact]
    public void QR_protokolu_se_precte_z_vykresleneho_PDF_pri_150_dpi()
    {
        var s = ProtocolLayoutTests.Snapshot(3);
        var layout = ProtocolPdf.Compose(s, Branding, "test", null, 1);
        var pdf = layout.Build();
        var result = Decode(pdf);
        Assert.NotNull(result);
        Assert.Equal("https://zaznamy.example.invalid/p/PRE-2026-000123", result!.Text);
        Assert.Equal("M", result.ResultMetadata[ResultMetadataType.ERROR_CORRECTION_LEVEL]?.ToString());

        var qr = layout.QrArea!.Value;
        Assert.True(qr.Width >= 30 * PdfLayout.Mm - 0.01, $"QR {qr.Width / PdfLayout.Mm:0.0} mm");
        Assert.Equal(qr.Width, qr.Height, 3);
    }

    [Fact]
    public void QR_potvrzeni_a_QR_jen_s_cislem_predani_se_prectou()
    {
        var s = ProtocolLayoutTests.Snapshot(1);
        var receipt = new ReceiptData(s.HandoverNumber, s.Case.CaseNumber, s.Sender, s.Recipient, s.SubmittedAt, s.SubmittedAt.AddHours(1),
            "Eva Vzorová", "mmch.ukazka", null, new string('b', 64), 1, s.TotalBytes, s.DetailUrl);
        Assert.Equal(s.DetailUrl, Decode(ReceiptPdf.Render(receipt, Branding, "test"))?.Text);
        // Bez veřejné adresy obsahuje QR jen číslo předání.
        Assert.Equal(s.HandoverNumber, Decode(ProtocolPdf.Render(s with { DetailUrl = null }, Branding, "test"))?.Text);
    }

    /// <summary>
    /// Tichá zóna 4 moduly kolem symbolu je v rastru čistě bílá a moduly jsou čistě černé (žádné šedé švy mezi moduly).
    /// </summary>
    [Fact]
    public void Ticha_zona_4_moduly_je_bila_a_moduly_jsou_cerne_bez_svu()
    {
        var s = ProtocolLayoutTests.Snapshot(3);
        var layout = ProtocolPdf.Compose(s, Branding, "test", null, 1);
        var (gray, w, h) = Raster(layout.Build(), 300);
        var qr = layout.QrArea!.Value;
        var scale = 300 / 72.0;
        var modules = Net.Codecrete.QrCodeGenerator.QrCode.EncodeTextAdvanced(s.DetailUrl!, Net.Codecrete.QrCodeGenerator.QrCode.Ecc.Medium, boostEcl: false);
        var module = qr.Width / modules.Size;
        int Px(double x) => (int)Math.Round(x * scale);
        int Py(double y) => (int)Math.Round((PdfLayout.PageHeight - y) * scale);
        byte At(double x, double y) => gray[Py(y) * w + Px(x)];

        // Tichá zóna: pás 4 moduly kolem symbolu (s rezervou půl modulu u hrany symbolu kvůli vyhlazení okraje).
        var quiet = PdfLayout.QrQuietModules * module;
        for (var t = 0.0; t <= 1.0; t += 0.02)
            foreach (var d in new[] { module * 0.6, quiet / 2, quiet - 0.5 })
            {
                var x = qr.Left - quiet + t * (qr.Width + 2 * quiet);
                var y = qr.Bottom - quiet + t * (qr.Height + 2 * quiet);
                Assert.True(At(x, qr.Top + d) > 250, "tichá zóna nahoře");
                Assert.True(At(x, qr.Bottom - d) > 250, "tichá zóna dole");
                Assert.True(At(qr.Left - d, y) > 250, "tichá zóna vlevo");
                Assert.True(At(qr.Right + d, y) > 250, "tichá zóna vpravo");
            }
        // Středy modulů: tmavé čistě černé, světlé čistě bílé. Hranice mezi dvěma sousedními tmavými moduly je černá (bez švu).
        for (var row = 0; row < modules.Size; row++)
            for (var col = 0; col < modules.Size; col++)
            {
                var cx = qr.Left + (col + 0.5) * module;
                var cy = qr.Top - (row + 0.5) * module;
                Assert.Equal(modules.GetModule(col, row) ? 0 : 255, At(cx, cy));
                if (col + 1 < modules.Size && modules.GetModule(col, row) && modules.GetModule(col + 1, row))
                    Assert.True(At(qr.Left + (col + 1) * module, cy) < 5, "šev mezi moduly ve řádku");
                if (row + 1 < modules.Size && modules.GetModule(col, row) && modules.GetModule(col, row + 1))
                    Assert.True(At(cx, qr.Top - (row + 1) * module) < 5, "šev mezi řádky modulů");
            }
    }
}
