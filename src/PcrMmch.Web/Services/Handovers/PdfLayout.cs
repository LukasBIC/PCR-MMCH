using System.Buffers.Binary;
using System.Reflection;
using Net.Codecrete.QrCodeGenerator;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Společná sazba dokumentů PDF (předávací protokol, potvrzení o převzetí): A4, font DejaVu Sans vložený v sestavení,
/// hlavička s logem a QR kódem, zalamování textu, zápatí a vyhrazené místo pro viditelnou pečeť.
/// Knihovny: PdfPig (Apache-2.0), Net.Codecrete.QrCodeGenerator (MIT) – vše offline.
/// </summary>
internal sealed class PdfLayout
{
    public static readonly (byte R, byte G, byte B) Ink = (0x1C, 0x29, 0x36);
    public static readonly (byte R, byte G, byte B) Blue = (0x21, 0x47, 0x71);
    public static readonly (byte R, byte G, byte B) Muted = (0x65, 0x77, 0x86);
    private static readonly (byte R, byte G, byte B) Line = (0xD6, 0xE4, 0xEA);

    private static readonly Lazy<byte[]> Regular = new(() => LoadFont("DejaVuSans"));
    private static readonly Lazy<byte[]> Bold = new(() => LoadFont("DejaVuSans-Bold"));

    public const double PageWidth = 595.28, PageHeight = 841.89, Margin = 56.7, Top = 51, Bottom = 62;
    public const double ContentWidth = PageWidth - 2 * Margin, KeyWidth = 128;

    /// <summary>Vyhrazené místo pro viditelnou pečeť/razítko (body PDF, poslední strana, vpravo).</summary>
    public const double SealWidth = 210, SealHeight = 84;

    public readonly PdfDocumentBuilder Builder = new();
    private readonly PdfDocumentBuilder.AddedFont _regular, _bold;
    private readonly List<PdfPageBuilder> _pages = [];
    private PdfPageBuilder _page = null!;
    private double _y;

    /// <summary>Kde je místo pro pečeť: číslo strany (od 1) a obdélník v bodech PDF. Null = nebylo vyhrazeno.</summary>
    public (int Page, PdfRectangle Rect)? SealArea { get; private set; }

    public int PageCount => _pages.Count;

    public PdfLayout()
    {
        _regular = Builder.AddTrueTypeFont(Regular.Value);
        _bold = Builder.AddTrueTypeFont(Bold.Value);
        NewPage();
    }

    private void NewPage()
    {
        _page = Builder.AddPage(PageWidth, PageHeight);
        _pages.Add(_page);
        _y = PageHeight - Top;
    }

    // ---- Hlavička -------------------------------------------------------------------------------------------

    /// <summary>
    /// Hlavička první strany: vlevo logo (PNG/JPEG, je-li), vedle něj „Odesílatel → Příjemce“ a právnická osoba,
    /// vpravo QR kód s popiskem. Nečitelné logo se tiše vynechá (dokument musí vzniknout vždy).
    /// </summary>
    public void Header(string? logoPath, string title, string subtitle, string? qrText, string? qrCaption)
    {
        const double logoMaxH = 52, logoMaxW = 64, qrSize = 72;
        var top = _y;
        var textX = Margin;
        if (LoadImage(logoPath) is { } img)
        {
            var scale = Math.Min(logoMaxH / img.Height, logoMaxW / img.Width);
            double w = img.Width * scale, h = img.Height * scale;
            var rect = new PdfRectangle(Margin, top - h, Margin + w, top);
            try
            {
                if (img.Png) _page.AddPng(img.Bytes, rect); else _page.AddJpeg(img.Bytes, rect);
                textX = Margin + w + 12;
            }
            catch (Exception) { /* poškozený obrázek – hlavička bez loga */ }
        }

        var textWidth = PageWidth - Margin - textX - (qrText is null ? 0 : qrSize + 14);
        _y = top - 12;
        Lines(title, 11, true, Blue, textX, textWidth);
        _y -= 2;
        Lines(subtitle, 8.5, false, Muted, textX, textWidth);
        var bottom = Math.Min(_y, top - logoMaxH);

        if (qrText is not null)
        {
            var x = PageWidth - Margin - qrSize;
            DrawQr(QrCode.EncodeText(qrText, QrCode.Ecc.Medium), x, top - qrSize, qrSize);
            if (qrCaption is not null)
            {
                var cw = Width(qrCaption, 7, false);
                Put(qrCaption, 7, false, Muted, PageWidth - Margin - Math.Min(cw, qrSize + 40), top - qrSize - 9);
            }
            bottom = Math.Min(bottom, top - qrSize - 12);
        }
        _y = bottom - 4;
        Rule(1.5, Blue);
        _y -= 14;
    }

    /// <summary>QR kód jako vyplněné obdélníky (sloučené vodorovné úseky) – vektorově, ostrý při tisku.</summary>
    private void DrawQr(QrCode qr, double x, double y, double size)
    {
        const int quiet = 2; // tichá zóna (kolem je navíc bílý okraj stránky)
        var n = qr.Size + 2 * quiet;
        var m = size / n;
        _page.SetStrokeColor(0, 0, 0);
        _page.SetTextAndFillColor(0, 0, 0);
        for (var row = 0; row < qr.Size; row++)
        {
            var col = 0;
            while (col < qr.Size)
            {
                if (!qr.GetModule(col, row)) { col++; continue; }
                var start = col;
                while (col < qr.Size && qr.GetModule(col, row)) col++;
                _page.DrawRectangle(new PdfPoint(x + (start + quiet) * m, y + size - (row + quiet + 1) * m),
                    (col - start) * m, m, 0, fill: true);
            }
        }
        _page.ResetColor();
    }

    // ---- Bloky textu ----------------------------------------------------------------------------------------

    public void KeepTogether(double height)
    {
        if (_y - height < Bottom) NewPage();
    }

    public void Space(double points) => _y -= points;

    public void Rule(double width, (byte R, byte G, byte B) color)
    {
        _y -= 3;
        _page.SetStrokeColor(color.R, color.G, color.B);
        _page.DrawLine(new PdfPoint(Margin, _y), new PdfPoint(PageWidth - Margin, _y), width);
        _page.ResetColor();
    }

    public void Text(string text, double size, bool bold = false, (byte R, byte G, byte B)? color = null, double indent = 0) =>
        Lines(text, size, bold, color ?? Ink, Margin + indent, ContentWidth - indent);

    public void Paragraph(string text, double size, (byte R, byte G, byte B)? color = null) => Text(text, size, color: color);

    /// <summary>Nadpis sekce; <paramref name="keepWith"/> = kolik místa musí zbýt pod ním (nadpis neosiří).</summary>
    public void Heading(string text, double keepWith = 60)
    {
        KeepTogether(keepWith);
        _y -= 12;
        Lines(text, 11, true, Ink, Margin, ContentWidth);
        _y -= 4;
    }

    public void KeyValue(string key, string value, double indent = 0, double size = 9.5, bool boldValue = true)
    {
        var x = Margin + indent;
        var valueLines = Wrap(value, size, boldValue, ContentWidth - indent - KeyWidth);
        KeepTogether(valueLines.Count * size * 1.35 + 6);
        var start = _y;
        Lines(key, size, false, Muted, x, KeyWidth - 8);
        var afterKey = _y;
        _y = start;
        Lines(value, size, boldValue, Ink, x + KeyWidth, ContentWidth - indent - KeyWidth);
        _y = Math.Min(_y, afterKey) - 3;
        _page.SetStrokeColor(0xED, 0xF1, 0xF6);
        _page.DrawLine(new PdfPoint(x, _y), new PdfPoint(PageWidth - Margin, _y), 0.4);
        _page.ResetColor();
        _y -= 4;
    }

    /// <summary>
    /// Vyhrazené místo pro viditelnou pečeť (čárkovaný rámeček s popiskem) vpravo pod textem.
    /// Poloha se vrací v <see cref="SealArea"/> – připojení pečeti ji použije pro vzhled podpisu.
    /// </summary>
    public void SealPlaceholder(string label)
    {
        KeepTogether(SealHeight + 24);
        _y -= 14;
        var rect = new PdfRectangle(PageWidth - Margin - SealWidth, _y - SealHeight, PageWidth - Margin, _y);
        DashedRect(rect);
        var lw = Width(label, 7.5, false);
        Put(label, 7.5, false, Muted, rect.Left + (SealWidth - lw) / 2, rect.Bottom + SealHeight / 2 - 3);
        SealArea = (_pages.Count, rect);
        _y = rect.Bottom - 6;
    }

    private void DashedRect(PdfRectangle r)
    {
        const double dash = 4, gap = 3;
        _page.SetStrokeColor(Muted.R, Muted.G, Muted.B);
        void Dashed(PdfPoint a, PdfPoint b)
        {
            var len = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
            double ux = (b.X - a.X) / len, uy = (b.Y - a.Y) / len;
            for (double t = 0; t < len; t += dash + gap)
            {
                var e = Math.Min(t + dash, len);
                _page.DrawLine(new PdfPoint(a.X + ux * t, a.Y + uy * t), new PdfPoint(a.X + ux * e, a.Y + uy * e), 0.6);
            }
        }
        Dashed(new PdfPoint(r.Left, r.Top), new PdfPoint(r.Right, r.Top));
        Dashed(new PdfPoint(r.Right, r.Top), new PdfPoint(r.Right, r.Bottom));
        Dashed(new PdfPoint(r.Right, r.Bottom), new PdfPoint(r.Left, r.Bottom));
        Dashed(new PdfPoint(r.Left, r.Bottom), new PdfPoint(r.Left, r.Top));
        _page.ResetColor();
    }

    public void Footers(Func<(int Number, int Total), string> text)
    {
        for (var i = 0; i < _pages.Count; i++)
        {
            var p = _pages[i];
            p.SetStrokeColor(Line.R, Line.G, Line.B);
            p.DrawLine(new PdfPoint(Margin, Bottom - 22), new PdfPoint(PageWidth - Margin, Bottom - 22), 0.5);
            p.ResetColor();
            p.SetTextAndFillColor(Muted.R, Muted.G, Muted.B);
            p.AddText(text((i + 1, _pages.Count)), 7.5, new PdfPoint(Margin, Bottom - 34), _regular);
            p.ResetColor();
        }
    }

    public byte[] Build() => Builder.Build();

    // ---- Interní ---------------------------------------------------------------------------------------------

    private void Put(string text, double size, bool bold, (byte R, byte G, byte B) color, double x, double y)
    {
        _page.SetTextAndFillColor(color.R, color.G, color.B);
        _page.AddText(text, size, new PdfPoint(x, y), bold ? _bold : _regular);
        _page.ResetColor();
    }

    private void Lines(string text, double size, bool bold, (byte R, byte G, byte B) color, double x, double width)
    {
        var leading = size * 1.35;
        foreach (var line in Wrap(text, size, bold, width))
        {
            if (_y - leading < Bottom) NewPage();
            _y -= leading;
            if (line.Length > 0)
                Put(line, size, bold, color, x, _y + size * 0.25);
        }
    }

    private double Width(string s, double size, bool bold)
    {
        if (s.Length == 0) return 0;
        var letters = _page.MeasureText(s, size, new PdfPoint(0, 0), bold ? _bold : _regular);
        return letters.Count == 0 ? 0 : letters[^1].EndBaseLine.X - letters[0].StartBaseLine.X;
    }

    /// <summary>Zalomí po slovech; příliš dlouhé slovo (např. název souboru) rozdělí po znacích.</summary>
    private List<string> Wrap(string text, double size, bool bold, double width)
    {
        var result = new List<string>();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in raw.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (Width(candidate, size, bold) <= width) { line = candidate; continue; }
                if (line.Length > 0) result.Add(line);
                line = word;
                while (Width(line, size, bold) > width && line.Length > 1)
                {
                    var cut = line.Length - 1;
                    while (cut > 1 && Width(line[..cut], size, bold) > width) cut--;
                    result.Add(line[..cut]);
                    line = line[cut..];
                }
            }
            result.Add(line);
        }
        return result;
    }

    private static byte[] LoadFont(string face)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Fonts.{face}.ttf")
                           ?? throw new InvalidOperationException($"Chybí vložený font {face}.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed record Image(byte[] Bytes, bool Png, int Width, int Height);

    /// <summary>Načte PNG/JPEG a zjistí rozměry z hlavičky (IHDR / SOFn). Nejvýše 2 MB.</summary>
    private static Image? LoadImage(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || new FileInfo(path).Length > 2 << 20) return null;
            var b = File.ReadAllBytes(path);
            if (b.Length > 24 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            {
                int w = (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(16)), h = (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20));
                return w > 0 && h > 0 ? new Image(b, true, w, h) : null;
            }
            if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
            {
                var i = 2;
                while (i + 9 < b.Length && b[i] == 0xFF)
                {
                    var marker = b[i + 1];
                    var len = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2));
                    if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    {
                        int h = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 5)), w = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 7));
                        return w > 0 && h > 0 ? new Image(b, false, w, h) : null;
                    }
                    i += 2 + len;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
