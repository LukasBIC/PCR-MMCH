using System.Reflection;
using PcrMmch.Web.Infrastructure;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Předávací protokol PDF generovaný ze snímku předání. Knihovna PdfPig (Apache-2.0),
/// font DejaVu Sans vložený v sestavení – nezávisí na systémových fontech ani na síti.
/// </summary>
public static class ProtocolPdf
{
    private static readonly Lazy<byte[]> Regular = new(() => LoadFont("DejaVuSans"));
    private static readonly Lazy<byte[]> Bold = new(() => LoadFont("DejaVuSans-Bold"));

    public static byte[] Render(HandoverSnapshot s, BrandingOptions b, string? appRevision)
    {
        var w = new Writer();
        w.Builder.DocumentInformation.Title = $"Předávací protokol {s.HandoverNumber}";
        w.Builder.DocumentInformation.Subject = "Předání videozáznamů";
        w.Builder.DocumentInformation.Author = s.Sender.Name;
        w.Builder.DocumentInformation.Creator = b.AppTitle;

        w.Text($"{b.LegalEntity} · {b.RecipientName}".ToUpperInvariant(), 8, bold: true, color: Writer.Blue);
        w.Rule(1.5, Writer.Blue);
        w.Space(14);
        w.Text("Předávací protokol videozáznamů", 16, bold: true);
        w.Space(2);
        w.Text($"Číslo předání {s.HandoverNumber} · {AppTime.Format(s.SubmittedAt)}", 11);
        w.Space(10);

        w.Heading("Údaje o předání");
        w.KeyValue("Číslo předání", s.HandoverNumber);
        w.KeyValue("Datum a čas odeslání", AppTime.Format(s.SubmittedAt) + " (Europe/Prague)");
        w.KeyValue("Předávající organizace", s.Sender.Name);
        w.KeyValue("Předal", $"{s.SubmittedBy.FullName} ({s.SubmittedBy.UserName})");
        w.KeyValue("Přebírající organizace", s.Recipient.Name);

        w.Heading("Údaje o případu");
        w.KeyValue("Číslo jednací", s.Case.CaseNumber);
        w.KeyValue("Název případu", s.Case.Title);
        w.KeyValue("Přestupce", s.Case.OffenderInfo);
        w.KeyValue("Popis případu", string.IsNullOrWhiteSpace(s.Case.Description) ? "—" : s.Case.Description!);
        w.KeyValue("Rok skartace", s.Case.ShredYear.ToString());

        w.Heading($"Předané videozáznamy ({s.Attachments.Count}, celkem {AppTime.FormatSize(s.TotalBytes)})");
        var n = 1;
        foreach (var a in s.Attachments)
        {
            w.KeepTogether(48);
            w.Text($"{n++}. {a.OriginalFileName}", 9, bold: true);
            w.Text($"Velikost: {AppTime.FormatSize(a.SizeBytes)} ({a.SizeBytes.ToString("N0", AppTime.Culture)} B) · typ {a.ContentType}", 8, color: Writer.Muted, indent: 12);
            w.Text($"SHA-256: {a.Sha256}", 7.5, indent: 12);
            w.Space(4);
        }

        w.Heading("Prohlášení");
        w.Paragraph(
            "Odesláním byly údaje i videozáznamy uzamčeny pro předávající organizaci. Údaje v tomto protokolu odpovídají " +
            "neměnnému snímku uloženému v aplikaci v okamžiku odeslání. Integritu souborů lze ověřit kontrolním součtem SHA-256. " +
            $"Převzetí potvrzuje {s.Recipient.ShortName} samostatně v aplikaci.", 9.5);
        w.Space(6);
        w.Paragraph("Protokol obsahuje osobní údaje – nakládejte s ním podle interních pravidel ochrany osobních údajů.", 8, color: Writer.Muted);

        var rev = string.IsNullOrEmpty(appRevision) ? "" : $" (revize {appRevision[..Math.Min(12, appRevision.Length)]})";
        w.Footers(page => $"{s.HandoverNumber} · vygenerováno aplikací {b.AppTitle}{rev} · strana {page.Number} / {page.Total}");
        return w.Builder.Build();
    }

    private static byte[] LoadFont(string face)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Fonts.{face}.ttf")
                           ?? throw new InvalidOperationException($"Chybí vložený font {face}.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Jednoduchá sazba shora dolů: zalamování podle šířky písmen, nové stránky, zápatí.</summary>
    private sealed class Writer
    {
        public static readonly (byte R, byte G, byte B) Text_ = (0x1C, 0x29, 0x36);
        public static readonly (byte R, byte G, byte B) Blue = (0x21, 0x47, 0x71);
        public static readonly (byte R, byte G, byte B) Muted = (0x65, 0x77, 0x86);
        private static readonly (byte R, byte G, byte B) Line = (0xD6, 0xE4, 0xEA);

        private const double PageWidth = 595.28, PageHeight = 841.89, Margin = 56.7, Top = 51, Bottom = 62;
        private const double ContentWidth = PageWidth - 2 * Margin, KeyWidth = 128;

        public readonly PdfDocumentBuilder Builder = new();
        private readonly PdfDocumentBuilder.AddedFont _regular, _bold;
        private readonly List<PdfPageBuilder> _pages = [];
        private PdfPageBuilder _page = null!;
        private double _y;

        public Writer()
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
            Lines(text, size, bold, color ?? Text_, Margin + indent, ContentWidth - indent);

        public void Paragraph(string text, double size, (byte R, byte G, byte B)? color = null) => Text(text, size, color: color);

        public void Heading(string text)
        {
            KeepTogether(60);
            _y -= 12;
            Lines(text, 11, true, Text_, Margin, ContentWidth);
            _y -= 4;
        }

        public void KeyValue(string key, string value)
        {
            const double size = 9.5;
            var valueLines = Wrap(value, size, true, ContentWidth - KeyWidth);
            KeepTogether(valueLines.Count * size * 1.35 + 6);
            var start = _y;
            Lines(key, size, false, Muted, Margin, KeyWidth - 8);
            var afterKey = _y;
            _y = start;
            Lines(value, size, true, Text_, Margin + KeyWidth, ContentWidth - KeyWidth);
            _y = Math.Min(_y, afterKey) - 3;
            _page.SetStrokeColor(0xED, 0xF1, 0xF6);
            _page.DrawLine(new PdfPoint(Margin, _y), new PdfPoint(PageWidth - Margin, _y), 0.4);
            _page.ResetColor();
            _y -= 4;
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

        private void Lines(string text, double size, bool bold, (byte R, byte G, byte B) color, double x, double width)
        {
            var leading = size * 1.35;
            foreach (var line in Wrap(text, size, bold, width))
            {
                if (_y - leading < Bottom) NewPage();
                _y -= leading;
                _page.SetTextAndFillColor(color.R, color.G, color.B);
                if (line.Length > 0)
                    _page.AddText(line, size, new PdfPoint(x, _y + size * 0.25), bold ? _bold : _regular);
                _page.ResetColor();
            }
        }

        private double Width(string s, double size, bool bold)
        {
            if (s.Length == 0) return 0;
            var letters = _page.MeasureText(s, size, new PdfPoint(0, 0), bold ? _bold : _regular);
            return letters.Count == 0 ? 0 : letters[^1].EndBaseLine.X - letters[0].StartBaseLine.X;
        }

        /// <summary>Zalomí po slovech; příliš dlouhé slovo (např. hash, název souboru) rozdělí po znacích.</summary>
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
    }
}
