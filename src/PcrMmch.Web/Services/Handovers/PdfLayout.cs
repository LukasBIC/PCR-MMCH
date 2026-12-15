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

    /// <summary>A4; okraje 15 mm po stranách, nahoře 14 mm, dole 18 mm (včetně zápatí).</summary>
    public const double PageWidth = 595.28, PageHeight = 841.89, Margin = 42.5, Top = 40, Bottom = 52;
    public const double ContentWidth = PageWidth - 2 * Margin, KeyWidth = 112;
    public const double Mm = 72 / 25.4;

    /// <summary>Vyhrazené místo pro viditelnou pečeť/razítko: 70 × 25 mm vedle prohlášení.</summary>
    public const double SealWidth = 70 * Mm, SealHeight = 25 * Mm;

    /// <summary>Výchozí velikost textu (min. 9 pt, čitelnost); menší jen kontrolní součty a zápatí.</summary>
    public const double Body = 9, Small = 8;

    public readonly PdfDocumentBuilder Builder = new();
    private readonly PdfDocumentBuilder.AddedFont _regular, _bold;
    private readonly List<PdfPageBuilder> _pages = [];
    private PdfPageBuilder _page = null!;
    private double _y;
    // Aktuální rámec sazby (sloupec): levý okraj a šířka.
    private double _x = Margin, _w = ContentWidth;
    // Záhlaví tabulky, které se zopakuje na nové straně (jen během Table).
    private Action? _repeatHeader;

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
        _repeatHeader?.Invoke();
    }

    // ---- Hlavička -------------------------------------------------------------------------------------------

    /// <summary>
    /// Hlavička první strany: vlevo logo (PNG/JPEG, je-li), vedle něj „Odesílatel → Příjemce“ a právnická osoba,
    /// vpravo QR kód s popiskem. Nečitelné logo se tiše vynechá (dokument musí vzniknout vždy).
    /// </summary>
    public void Header(string? logoPath, string title, string subtitle, string? qrText, string? qrCaption)
    {
        const double logoMaxH = 14 * Mm, logoMaxW = 30 * Mm, qrSize = 15 * Mm;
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
        _y = top - 8;
        Lines(title, 10.5, true, Blue, textX, textWidth);
        _y -= 1;
        Lines(subtitle, Body, false, Muted, textX, textWidth);
        var bottom = Math.Min(_y, top - logoMaxH);

        if (qrText is not null)
        {
            var x = PageWidth - Margin - qrSize;
            DrawQr(QrCode.EncodeText(qrText, QrCode.Ecc.Medium), x, top - qrSize, qrSize);
            if (qrCaption is not null)
            {
                var cw = Width(qrCaption, 7, false);
                Put(qrCaption, 7, false, Muted, PageWidth - Margin - Math.Min(cw, qrSize + 40), top - qrSize - 8);
            }
            bottom = Math.Min(bottom, top - qrSize - 10);
        }
        _y = bottom - 2;
        Rule(1.2, Blue);
        _y -= 6;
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
        Lines(text, size, bold, color ?? Ink, _x + indent, _w - indent);

    public void Paragraph(string text, double size, (byte R, byte G, byte B)? color = null) => Text(text, size, color: color);

    /// <summary>Nadpis sekce; <paramref name="keepWith"/> = kolik místa musí zbýt pod ním (nadpis neosiří).</summary>
    public void Heading(string text, double keepWith = 50)
    {
        KeepTogether(keepWith);
        _y -= 7;
        Lines(text, 10.5, true, Blue, _x, _w);
        _y -= 2;
    }

    /// <summary>Řádek „klíč – hodnota“ v aktuálním rámci; <paramref name="keyWidth"/> null = výchozí šířka klíče.</summary>
    public void KeyValue(string key, string value, double? keyWidth = null, double size = Body, bool boldValue = true)
    {
        var kw = keyWidth ?? Math.Min(KeyWidth, _w * 0.36);
        var valueLines = Wrap(value, size, boldValue, _w - kw);
        KeepTogether(valueLines.Count * size * 1.3 + 4);
        var start = _y;
        Lines(key, size, false, Muted, _x, kw - 6, 1.3);
        var afterKey = _y;
        _y = start;
        Lines(value, size, boldValue, Ink, _x + kw, _w - kw, 1.3);
        _y = Math.Min(_y, afterKey) - 1.5;
        _page.SetStrokeColor(0xE3, 0xE9, 0xEF);
        _page.DrawLine(new PdfPoint(_x, _y), new PdfPoint(_x + _w, _y), 0.4);
        _page.ResetColor();
        _y -= 1.5;
    }

    /// <summary>
    /// Sloupce vedle sebe (stejná šířka, mezera 18 pt). Každý sloupec se sází od stejné výšky, pokračuje se pod nejdelším.
    /// Sloupce mají být krátké (údaje o předání), proto se předem drží na jedné straně.
    /// </summary>
    public void Columns(double keepHeight, params Action[] columns)
    {
        const double gap = 18;
        KeepTogether(keepHeight);
        var start = _y;
        var page = _pages.Count;
        var width = (ContentWidth - gap * (columns.Length - 1)) / columns.Length;
        var lowest = start;
        for (var i = 0; i < columns.Length; i++)
        {
            (_x, _w, _y) = (Margin + i * (width + gap), width, start);
            columns[i]();
            if (_pages.Count != page) throw new InvalidOperationException("Sloupce se nevešly na stranu – zvyšte keepHeight.");
            lowest = Math.Min(lowest, _y);
        }
        (_x, _w, _y) = (Margin, ContentWidth, lowest);
    }

    /// <summary>Úsek textu v buňce tabulky.</summary>
    public sealed record Run(string Text, double Size = Body, bool Bold = false, (byte R, byte G, byte B)? Color = null);

    /// <summary>
    /// Tabulka přes celou šířku: záhlaví, řádky oddělené linkou. Buňka = několik úseků textu pod sebou (zalamují se).
    /// Řádek se nedělí; když se nevejde, pokračuje na další straně se zopakovaným záhlavím – nic se neuřízne.
    /// </summary>
    public void Table(IReadOnlyList<(string Header, double Width, bool Right)> cols, IEnumerable<IReadOnlyList<IReadOnlyList<Run>>> rows)
    {
        var total = cols.Sum(c => c.Width);
        var widths = cols.Select(c => c.Width / total * ContentWidth).ToArray();
        const double pad = 4;

        void Header()
        {
            var x = Margin;
            _y -= Body * 1.3;
            for (var i = 0; i < cols.Count; i++)
            {
                var hx = cols[i].Right ? x + widths[i] - pad - Width(cols[i].Header, Body, true) : x;
                Put(cols[i].Header, Body, true, Muted, hx, _y + Body * 0.25);
                x += widths[i];
            }
            _y -= 3;
            _page.SetStrokeColor(Muted.R, Muted.G, Muted.B);
            _page.DrawLine(new PdfPoint(Margin, _y), new PdfPoint(PageWidth - Margin, _y), 0.6);
            _page.ResetColor();
            _y -= 1;
        }

        double CellHeight(IReadOnlyList<Run> cell, double w) =>
            cell.Sum(r => Wrap(r.Text, r.Size, r.Bold, w - pad).Count * r.Size * 1.28);

        KeepTogether(Body * 1.3 * 4 + 6);
        Header();
        _repeatHeader = Header;
        try
        {
            foreach (var row in rows)
            {
                var height = row.Select((cell, i) => CellHeight(cell, widths[i])).Max() + 4;
                if (_y - height < Bottom) NewPage();   // NewPage zopakuje záhlaví
                var top = _y - 1.5;
                var x = Margin;
                for (var i = 0; i < row.Count; i++)
                {
                    _y = top;
                    foreach (var r in row[i])
                    {
                        foreach (var line in Wrap(r.Text, r.Size, r.Bold, widths[i] - pad))
                        {
                            _y -= r.Size * 1.28;
                            if (line.Length == 0) continue;
                            var lx = cols[i].Right ? x + widths[i] - pad - Width(line, r.Size, r.Bold) : x;
                            Put(line, r.Size, r.Bold, r.Color ?? Ink, lx, _y + r.Size * 0.25);
                        }
                    }
                    x += widths[i];
                }
                _y = top - height + 1.5;
                _page.SetStrokeColor(0xE3, 0xE9, 0xEF);
                _page.DrawLine(new PdfPoint(Margin, _y), new PdfPoint(PageWidth - Margin, _y), 0.4);
                _page.ResetColor();
            }
        }
        finally { _repeatHeader = null; }
    }

    /// <summary>
    /// Prohlášení vlevo a vedle něj vyhrazené místo pro viditelnou pečeť (čárkovaný rámeček 70 × 25 mm s popiskem).
    /// Blok se nedělí mezi strany. Poloha rámečku se vrací v <see cref="SealArea"/> – připojení pečeti ji použije pro vzhled podpisu.
    /// </summary>
    /// <param name="stamp">Údaje pečeti: místo popisku se do rámečku vykreslí viditelné razítko (organizace, datum a čas).</param>
    public void TextBesideSeal(string heading, IReadOnlyList<Run> paragraphs, string sealLabel, SealStamp? stamp = null)
    {
        const double gap = 14;
        var textWidth = ContentWidth - SealWidth - gap;
        var textHeight = 10.5 * 1.35 + 2 + paragraphs.Sum(r => Wrap(r.Text, r.Size, r.Bold, textWidth).Count * r.Size * 1.3 + 2);
        KeepTogether(Math.Max(textHeight, SealHeight + 4) + 8);
        _y -= 6;
        var top = _y;
        (_x, _w) = (Margin, textWidth);
        Lines(heading, 10.5, true, Blue, _x, _w);
        _y -= 2;
        foreach (var r in paragraphs)
        {
            Lines(r.Text, r.Size, r.Bold, r.Color ?? Ink, _x, _w, 1.3);
            _y -= 2;
        }
        (_x, _w) = (Margin, ContentWidth);

        var rect = new PdfRectangle(PageWidth - Margin - SealWidth, top - SealHeight - 2, PageWidth - Margin, top - 2);
        if (stamp is null)
        {
            DashedRect(rect);
            var lw = Width(sealLabel, 7.5, false);
            Put(sealLabel, 7.5, false, Muted, rect.Left + (SealWidth - lw) / 2, rect.Bottom + SealHeight / 2 - 3);
        }
        else
            Stamp(rect, stamp);
        SealArea = (_pages.Count, rect);
        _y = Math.Min(_y, rect.Bottom) - 4;
    }

    /// <summary>Viditelné razítko pečeti uvnitř rámečku (obrys kreslí vzhled podpisového pole).</summary>
    private void Stamp(PdfRectangle r, SealStamp s)
    {
        const double pad = 6;
        var width = r.Width - 2 * pad;
        var y = r.Top - pad - 8;
        void Row(string text, double size, bool bold, (byte R, byte G, byte B) color, int maxLines)
        {
            foreach (var line in Wrap(text, size, bold, width).Take(maxLines))
            {
                Put(line, size, bold, color, r.Left + pad, y);
                y -= size * 1.25;
            }
        }
        Row("Elektronicky zapečetěno", 8, true, Blue, 1);
        Row(s.Organization, 8, true, Ink, 2);
        Row(Infrastructure.AppTime.FormatWithZone(s.At).Replace(" · ", " "), 7.5, false, Ink, 1);
        Row($"Pečeť: {s.CommonName}", 7, false, Muted, 2);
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
            p.DrawLine(new PdfPoint(Margin, Bottom - 18), new PdfPoint(PageWidth - Margin, Bottom - 18), 0.5);
            p.ResetColor();
            p.SetTextAndFillColor(Muted.R, Muted.G, Muted.B);
            p.AddText(text((i + 1, _pages.Count)), 7.5, new PdfPoint(Margin, Bottom - 29), _regular);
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

    private void Lines(string text, double size, bool bold, (byte R, byte G, byte B) color, double x, double width, double leadingFactor = 1.35)
    {
        var leading = size * leadingFactor;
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
