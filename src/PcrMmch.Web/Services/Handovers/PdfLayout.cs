using System.Buffers.Binary;
using System.Reflection;
using Net.Codecrete.QrCodeGenerator;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Sazba předávacího protokolu PDF: A4, font DejaVu Sans vložený v sestavení, hlavička s logem, bloky v jednom sloupci,
/// zalamování textu, zápatí, na poslední straně QR kód a vyhrazené místo pro viditelnou pečeť.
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

    // ---- Hlavička ----------------------------------------------------------------------------------------------

    /// <summary>
    /// QR kód: strana symbolu (bez tiché zóny) nejméně 20 mm, tichá zóna 4 moduly, korekce chyb M. Čitelnost při 150 dpi
    /// ověřuje test dekódováním vykreslené stránky.
    /// </summary>
    public const double QrSymbolSize = 20 * Mm;
    public const int QrQuietModules = 4;

    /// <summary>Svislá mezera mezi bloky dokumentu (cca 8 mm).</summary>
    public const double BlockGap = 8 * Mm;

    /// <summary>
    /// Hlavička první strany: vlevo logo (PNG/JPEG, je-li), vedle něj „Odesílatel → Příjemce“ a právnická osoba,
    /// pod ní linka přes celou šířku a titulek dokumentu. Nečitelné logo se tiše vynechá (dokument musí vzniknout vždy).
    /// </summary>
    public void Header(string? logoPath, string parties, string subtitle, string title)
    {
        const double logoMaxH = 14 * Mm, logoMaxW = 30 * Mm;
        var top = _y;
        var right = PageWidth - Margin;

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

        _y = top - 8;
        Lines(parties, 10.5, true, Blue, textX, right - textX);
        _y -= 1;
        Lines(subtitle, Body, false, Muted, textX, right - textX);
        _y = Math.Min(_y, top - logoMaxH) - 2;
        _y -= 3;
        _page.SetStrokeColor(Blue.R, Blue.G, Blue.B);
        _page.DrawLine(new PdfPoint(Margin, _y), new PdfPoint(right, _y), 1.2);
        _page.ResetColor();
        _y -= 6;
        Lines(title, 15, true, Ink, Margin, right - Margin);
    }

    /// <summary>Poloha symbolu QR (bez tiché zóny) a číslo strany (od 1) – pro testy čitelnosti a rozvržení.</summary>
    public PdfRectangle? QrArea { get; private set; }
    public int QrPage { get; private set; }

    /// <summary>
    /// QR kód vektorově: všechny tmavé moduly jako obdélníky jedné cesty vyplněné černou bez obrysu (operátor f),
    /// takže mezi moduly nevznikají švy ani rozmazané okraje. Bílé pozadí včetně tiché zóny je výslovně vyplněné.
    /// </summary>
    private void DrawQr(QrCode qr, double x, double y, double module)
    {
        var ops = _page.CurrentStream.Operations;
        var size = module * qr.Size;
        var q = module * QrQuietModules;
        ops.Add(UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState.Push.Value);
        ops.Add(new UglyToad.PdfPig.Graphics.Operations.SetNonStrokeColorDeviceGray(1));
        ops.Add(new UglyToad.PdfPig.Graphics.Operations.PathConstruction.AppendRectangle(x - q, y - q, size + 2 * q, size + 2 * q));
        ops.Add(UglyToad.PdfPig.Graphics.Operations.PathPainting.FillPathNonZeroWinding.Value);
        ops.Add(new UglyToad.PdfPig.Graphics.Operations.SetNonStrokeColorDeviceGray(0));
        for (var row = 0; row < qr.Size; row++)
        {
            var col = 0;
            while (col < qr.Size)
            {
                if (!qr.GetModule(col, row)) { col++; continue; }
                var start = col;
                while (col < qr.Size && qr.GetModule(col, row)) col++;
                ops.Add(new UglyToad.PdfPig.Graphics.Operations.PathConstruction.AppendRectangle(
                    x + start * module, y + size - (row + 1) * module, (col - start) * module, module));
            }
        }
        ops.Add(UglyToad.PdfPig.Graphics.Operations.PathPainting.FillPathNonZeroWinding.Value);
        ops.Add(UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState.Pop.Value);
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

    /// <summary>
    /// Nový blok dokumentu: mezera <see cref="BlockGap"/> (kromě prvního bloku) a nadpis. Mezera se na začátku nové strany
    /// neopakuje (nadpis, který se nevejde, začne nahoře na další straně).
    /// </summary>
    public void Section(string text, double keepWith = 50, bool first = false)
    {
        if (!first) _y -= BlockGap - 7;   // Heading přidává 7 pt nad nadpisem → mezi bloky celkem cca 8 mm
        Heading(text, keepWith);
    }

    /// <summary>Řádek „klíč – hodnota“ v aktuálním rámci; <paramref name="keyWidth"/> null = výchozí šířka klíče.</summary>
    public void KeyValue(string key, string value, double? keyWidth = null, double size = Body, bool boldValue = false)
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
    /// Závěr dokumentu: blok prohlášení přes celou šířku (s mezerou <see cref="BlockGap"/>) a na poslední straně nad čarou
    /// zápatí vlevo QR kód (<see cref="QrSymbolSize"/>, s popiskem vpravo od něj) a vpravo rámeček pečeti (70 × 25 mm)
    /// na pevné pozici – bez ohledu na délku obsahu. Když by se prohlášení s pásem QR/pečeti překrývalo, přejde prohlášení
    /// i pás na novou stranu (pečeť se od prohlášení neodděluje). Bez razítka čárkovaný rámeček s popiskem, s razítkem
    /// viditelná pečeť. Polohy se vrací v <see cref="SealArea"/> a <see cref="QrArea"/>.
    /// </summary>
    public void DeclarationAndSeal(string heading, IReadOnlyList<Run> paragraphs, string sealLabel, SealStamp? stamp = null,
        string? qrText = null, string? qrCaption = null)
    {
        const double gap = 8;
        _y -= BlockGap - 6;
        var height = 6 + 10.5 * 1.35 + 2 + paragraphs.Sum(r => Wrap(r.Text, r.Size, r.Bold, ContentWidth).Count * r.Size * 1.3 + 2);
        if (_y - height - gap < SealRect.Top) NewPage();
        _y -= 6;
        Lines(heading, 10.5, true, Blue, Margin, ContentWidth);
        _y -= 2;
        foreach (var r in paragraphs)
        {
            Lines(r.Text, r.Size, r.Bold, r.Color ?? Ink, Margin, ContentWidth, 1.3);
            _y -= 2;
        }

        var rect = SealRect;
        if (stamp is null)
        {
            DashedRect(rect);
            var lw = Width(sealLabel, 7.5, false);
            Put(sealLabel, 7.5, false, Muted, rect.Left + (SealWidth - lw) / 2, rect.Bottom + SealHeight / 2 - 3);
        }
        else
            Stamp(rect, stamp);
        SealArea = (_pages.Count, rect);

        if (qrText is not null)
        {
            var qr = QrCode.EncodeTextAdvanced(qrText, QrCode.Ecc.Medium, boostEcl: false);
            // Modul zaokrouhlený nahoru na setiny bodu – symbol je vždy aspoň QrSymbolSize.
            var module = Math.Ceiling(QrSymbolSize / qr.Size * 100) / 100;
            var symbol = module * qr.Size;
            var quiet = module * QrQuietModules;
            var x = Margin;           // tichá zóna vlevo zasahuje do bílého okraje stránky
            var y = rect.Bottom;      // spodní hrana zarovnaná s rámečkem pečeti, nad čarou zápatí
            DrawQr(qr, x, y, module);
            QrArea = new PdfRectangle(x, y, x + symbol, y + symbol);
            QrPage = _pages.Count;
            if (!string.IsNullOrWhiteSpace(qrCaption))
            {
                var tx = x + symbol + quiet + 2;
                var tw = rect.Left - 12 - tx;
                var saved = _y;
                _y = y + symbol + 1;
                Lines(qrCaption, 7.5, true, Muted, tx, tw, 1.25);
                Lines(qrText, 7, false, Muted, tx, tw, 1.25);
                _y = saved;
            }
        }
        _y = rect.Bottom;
    }

    /// <summary>Pevná poloha rámečku pečeti: pravý dolní roh oblasti sazby (nad zápatím).</summary>
    public static PdfRectangle SealRect => new(PageWidth - Margin - SealWidth, Bottom + 2, PageWidth - Margin, Bottom + 2 + SealHeight);

    /// <summary>Aktuální svislá pozice sazby (body od spodního okraje stránky) – pro testy rozvržení.</summary>
    public double CursorY => _y;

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
