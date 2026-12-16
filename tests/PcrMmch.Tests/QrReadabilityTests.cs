using Docnet.Core;
using Docnet.Core.Models;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Handovers;
using ZXing;
using ZXing.Common;

namespace PcrMmch.Tests;

/// <summary>
/// Čitelnost QR kódu v PDF: dokument se vykreslí rastrově (PDFium) při 150 dpi a kód se dekóduje (ZXing) –
/// obdoba tisku a focení telefonem. Ověřuje se i velikost symbolu (20 mm na poslední straně), tichá zóna a korekce chyb M.
/// </summary>
public class QrReadabilityTests
{
    private const int Dpi = 150;
    private static readonly BrandingOptions Branding = new();

    /// <summary>Strana (od 1; výchozí poslední – tam je QR) jako šedotónový obraz (průhledné pozadí → bílé).</summary>
    public static (byte[] Gray, int Width, int Height) Raster(byte[] pdf, int dpi = Dpi, int? pageNumber = null)
    {
        using var reader = DocLib.Instance.GetDocReader(pdf, new PageDimensions(dpi / 72.0));
        using var page = reader.GetPageReader((pageNumber ?? reader.GetPageCount()) - 1);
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

    public static Result? Decode(byte[] pdf, int dpi = Dpi, int? pageNumber = null)
    {
        var (gray, w, h) = Raster(pdf, dpi, pageNumber);
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = false,
            Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = false, PureBarcode = false },
        };
        return reader.Decode(new RGBLuminanceSource(gray, w, h, RGBLuminanceSource.BitmapFormat.Gray8));
    }

    /// <summary>QR 20 × 20 mm se při 150 dpi přečte – jedno- i vícestránkový protokol (QR je na poslední straně).</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(30)]
    public void QR_protokolu_se_precte_z_vykresleneho_PDF_pri_150_dpi(int videos)
    {
        var s = ProtocolLayoutTests.Snapshot(videos);
        var r = ProtocolPdf.RenderSealable(s, Branding, "test", null, null);
        var result = Decode(r.Bytes, Dpi, r.QrPage);
        Assert.NotNull(result);
        Assert.Equal("https://zaznamy.example.invalid/p/PRE-2026-000123", result!.Text);
        Assert.Equal("M", result.ResultMetadata[ResultMetadataType.ERROR_CORRECTION_LEVEL]?.ToString());

        var qr = r.QrArea!.Value;
        Assert.InRange(qr.Width / PdfLayout.Mm, 20, 20.6);
        Assert.Equal(qr.Width, qr.Height, 3);
    }

    /// <summary>Delší adresa (víc modulů) se při 20 mm a 150 dpi stále přečte; bez veřejné adresy QR nese číslo předání.</summary>
    [Fact]
    public void QR_s_delsi_adresou_a_QR_jen_s_cislem_predani_se_prectou()
    {
        var s = ProtocolLayoutTests.Snapshot(1);
        var longUrl = "https://videozaznamy-predani.mesto-ukazkov.example.invalid/p/PRE-2026-000123";
        Assert.Equal(longUrl, Decode(ProtocolPdf.Render(s with { DetailUrl = longUrl }, Branding, "test"))?.Text);
        Assert.Equal(s.HandoverNumber, Decode(ProtocolPdf.Render(s with { DetailUrl = null }, Branding, "test"))?.Text);
    }

    /// <summary>
    /// Tichá zóna 4 moduly kolem symbolu je v rastru čistě bílá a moduly jsou čistě černé (žádné šedé švy mezi moduly).
    /// Poloha symbolu se měří přímo v rastru (PDFium zaokrouhluje rozměr bitmapy, u spodního okraje stránky by výpočet
    /// ze souřadnic PDF ujel o několik pixelů); velikost a poloha v PDF ověřují testy rozvržení.
    /// </summary>
    [Fact]
    public void Ticha_zona_4_moduly_je_bila_a_moduly_jsou_cerne_bez_svu()
    {
        const int dpi = 300;
        var s = ProtocolLayoutTests.Snapshot(3);
        var r = ProtocolPdf.RenderSealable(s, Branding, "test", null, null);
        var (gray, w, h) = Raster(r.Bytes, dpi, r.QrPage);
        var qr = r.QrArea!.Value;
        var modules = Net.Codecrete.QrCodeGenerator.QrCode.EncodeTextAdvanced(s.DetailUrl!, Net.Codecrete.QrCodeGenerator.QrCode.Ecc.Medium, boostEcl: false);
        double sx = w / PdfLayout.PageWidth, sy = h / PdfLayout.PageHeight;
        var modulePt = qr.Width / modules.Size;

        // Skutečné hranice symbolu v rastru: tmavé pixely v okolí očekávané polohy (± 2 moduly).
        int ex0 = (int)((qr.Left - 2 * modulePt) * sx), ex1 = (int)((qr.Right + 2 * modulePt) * sx);
        int ey0 = (int)((PdfLayout.PageHeight - qr.Top - 2 * modulePt) * sy), ey1 = (int)((PdfLayout.PageHeight - qr.Bottom + 2 * modulePt) * sy);
        int minX = int.MaxValue, maxX = 0, minY = int.MaxValue, maxY = 0;
        for (var y = ey0; y <= ey1; y++)
            for (var x = ex0; x <= ex1; x++)
                if (gray[y * w + x] < 128) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
        double modX = (maxX - minX + 1.0) / modules.Size, modY = (maxY - minY + 1.0) / modules.Size;
        Assert.InRange(modX / sx, modulePt * 0.95, modulePt * 1.05);   // velikost v rastru odpovídá PDF
        Assert.InRange(modY / sy, modulePt * 0.95, modulePt * 1.05);
        byte At(double x, double y) => gray[(int)Math.Round(y) * w + (int)Math.Round(x)];

        // Tichá zóna: pás 4 moduly kolem symbolu (s rezervou půl modulu u hrany symbolu kvůli vyhlazení okraje).
        var qx = PdfLayout.QrQuietModules * modX;
        var qy = PdfLayout.QrQuietModules * modY;
        for (var t = 0.0; t <= 1.0; t += 0.02)
            foreach (var f in new[] { 0.6, 2.0, PdfLayout.QrQuietModules - 0.3 })
            {
                var x = minX - qx + t * (maxX - minX + 2 * qx);
                var y = minY - qy + t * (maxY - minY + 2 * qy);
                Assert.True(At(x, minY - f * modY) > 250, "tichá zóna nahoře");
                Assert.True(At(x, maxY + f * modY) > 250, "tichá zóna dole");
                Assert.True(At(minX - f * modX, y) > 250, "tichá zóna vlevo");
                Assert.True(At(maxX + f * modX, y) > 250, "tichá zóna vpravo");
            }
        // Středy modulů: tmavé čistě černé, světlé čistě bílé. Hranice mezi dvěma sousedními tmavými moduly je černá (bez švu).
        for (var row = 0; row < modules.Size; row++)
            for (var col = 0; col < modules.Size; col++)
            {
                var cx = minX + (col + 0.5) * modX;
                var cy = minY + (row + 0.5) * modY;
                Assert.Equal(modules.GetModule(col, row) ? 0 : 255, At(cx, cy));
                if (col + 1 < modules.Size && modules.GetModule(col, row) && modules.GetModule(col + 1, row))
                    Assert.True(At(minX + (col + 1) * modX, cy) < 5, "šev mezi moduly ve řádku");
                if (row + 1 < modules.Size && modules.GetModule(col, row) && modules.GetModule(col, row + 1))
                    Assert.True(At(cx, minY + (row + 1) * modY) < 5, "šev mezi řádky modulů");
            }
    }
}
