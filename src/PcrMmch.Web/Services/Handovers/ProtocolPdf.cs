using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Předávací protokol PDF generovaný ze snímku předání (jen při odeslání; uložené protokoly se nikdy nepřegenerovávají).
/// Snímek schématu 1 se vykreslí bez nových částí (profil předávajícího, účel, údaje o záznamech).
/// </summary>
public static class ProtocolPdf
{
    public const string SealLabel = "Místo pro elektronickou pečeť";

    public static byte[] Render(HandoverSnapshot s, BrandingOptions b, string appVersion, string? logoPath = null) =>
        RenderSealable(s, b, appVersion, logoPath, null).Bytes;

    /// <summary>Sazba s polohou rámečku pečeti; s <paramref name="stamp"/> obsahuje rámeček viditelné razítko.</summary>
    public static RenderedPdf RenderSealable(HandoverSnapshot s, BrandingOptions b, string appVersion, string? logoPath, SealStamp? stamp) =>
        PdfTexts.WithPageCount(pages => Compose(s, b, appVersion, logoPath, pages, stamp));

    /// <summary>
    /// Sazba na jednu A4 pro běžný případ (do cca 5 videí): kompaktní hlavička, údaje o předání a předávající ve dvou
    /// sloupcích, videa jako tabulka (při velkém počtu pokračuje na dalších stranách se zopakovaným záhlavím),
    /// prohlášení s místem pro pečeť vedle sebe.
    /// </summary>
    internal static PdfLayout Compose(HandoverSnapshot s, BrandingOptions b, string appVersion, string? logoPath, int pageCount, SealStamp? stamp = null)
    {
        var w = new PdfLayout();
        w.Builder.DocumentInformation.Title = $"Předávací protokol {s.HandoverNumber}";
        w.Builder.DocumentInformation.Subject = "Předání videozáznamů";
        w.Builder.DocumentInformation.Author = s.Sender.Name;
        w.Builder.DocumentInformation.Creator = b.AppTitle;

        w.Header(logoPath, PdfTexts.Parties(b, s.Sender, s.Recipient), PdfTexts.Subtitle(b),
            PdfTexts.QrText(s.HandoverNumber, s.DetailUrl), s.HandoverNumber);
        w.Text("Předávací protokol videozáznamů", 15, bold: true);

        var u = s.SubmittedBy;
        w.Columns(150,
            () =>
            {
                w.Heading("Údaje o předání");
                w.KeyValue("Číslo předání", s.HandoverNumber);
                w.KeyValue("Odesláno", AppTime.FormatWithZone(s.SubmittedAt));
                w.KeyValue("Předává", s.Sender.Name);
                w.KeyValue("Přebírá", s.Recipient.Name);
                if (pageCount > 1) w.KeyValue("Počet stran", pageCount.ToString());
                w.KeyValue("Přílohy", $"{PdfTexts.Videos(s.Attachments.Count)} ({AppTime.FormatSize(s.TotalBytes)}), seznam níže");
            },
            () =>
            {
                w.Heading("Předávající");
                w.KeyValue("Jméno", $"{u.FullName} ({u.UserName})");
                if (s.Schema >= 2)
                {
                    // Prázdná pole profilu se vynechají.
                    foreach (var (key, value) in new[] { ("Útvar", u.Unit), ("Služební číslo", u.ServiceNumber), ("Telefon", u.Phone), ("E-mail", u.Email) })
                        if (!string.IsNullOrWhiteSpace(value)) w.KeyValue(key, value.Trim());
                }
            });

        w.Heading("Údaje o případu");
        w.KeyValue("Číslo jednací", s.Case.CaseNumber);
        if (s.Case.OffenseKind is { } kind)
            w.KeyValue("Druh přestupku", CaseDisplay.KindLabel(kind));
        w.KeyValue("Název případu", s.Case.Title);
        w.KeyValue("Přestupce", s.Case.OffenderInfo);
        if (!string.IsNullOrWhiteSpace(s.Case.Description))
            w.KeyValue("Popis případu", s.Case.Description.Trim());
        w.KeyValue("Rok skartace", s.Case.ShredYear.ToString());
        if (!string.IsNullOrWhiteSpace(s.Purpose))
            w.KeyValue("Účel a právní základ", s.Purpose.Trim(), boldValue: false);

        w.Heading($"Předané videozáznamy ({s.Attachments.Count}, celkem {AppTime.FormatSize(s.TotalBytes)})", keepWith: 90);
        var rows = s.Attachments.Select((a, i) =>
        {
            var name = new List<PdfLayout.Run>
            {
                new(a.OriginalFileName, Bold: true),
                new($"SHA-256: {AppTime.GroupHash(a.Sha256)}", PdfLayout.Small, Color: PdfLayout.Muted),
            };
            var extra = string.Join(" · ", new[]
            {
                string.IsNullOrWhiteSpace(a.RecordingSource) ? null : $"Zdroj: {a.RecordingSource.Trim()}",
                string.IsNullOrWhiteSpace(a.Note) ? null : $"Poznámka: {a.Note.Trim()}",
            }.OfType<string>());
            if (extra.Length > 0) name.Add(new(extra, PdfLayout.Small));
            var duration = s.Schema < 2 || a.DurationSeconds is null ? "—"
                : AppTime.FormatDuration(a.DurationSeconds) + (a.DurationManual ? " (ručně)" : "");
            return (IReadOnlyList<IReadOnlyList<PdfLayout.Run>>)
            [
                [new($"{i + 1}.")],
                name,
                [new(AppTime.FormatSize(a.SizeBytes))],
                [new(duration)],
                a.RecordedAt is { } rec
                    ? [new(AppTime.FormatDate(rec)), new($"{AppTime.Format(rec).Split(" · ")[1]} {AppTime.ZoneAbbreviation(rec)}")]
                    : [new("—")],
            ];
        });
        w.Table([("č.", 4, false), ("Název souboru a SHA-256", 59, false), ("Velikost", 10.5, true), ("Délka", 11.5, true), ("Pořízeno", 15, false)], rows);

        w.TextBesideSeal("Prohlášení",
        [
            new("Údaje odpovídají neměnnému snímku z okamžiku odeslání, integritu souborů ověří SHA-256. " +
                $"Převzetí potvrzuje {s.Recipient.ShortName} v aplikaci."),
            new("Obsahuje osobní údaje.", Color: PdfLayout.Muted),
        ], SealLabel, stamp);

        w.Footers(page => $"{s.HandoverNumber} · vygenerováno aplikací {b.AppTitle}, {appVersion} · strana {page.Number} / {page.Total}");
        return w;
    }
}

/// <summary>Společné texty dokumentů PDF.</summary>
internal static class PdfTexts
{
    public static string Parties(BrandingOptions b, SnapshotParty sender, SnapshotParty recipient) =>
        $"{(string.IsNullOrWhiteSpace(b.SenderNameCompact) ? sender.Name : b.SenderNameCompact)} → {recipient.Name}";

    public static string Subtitle(BrandingOptions b) => $"{b.LegalEntity} · {b.AppTitle}";

    /// <summary>Obsah QR: číslo předání a (je-li nastavena veřejná adresa) odkaz na detail.</summary>
    public static string QrText(string number, string? url) => url is null ? number : $"{number}\n{url}";

    public static string OrDash(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();

    /// <summary>
    /// Sazba s údajem o počtu stran: počet se zjistí zkušební sazbou a sází se znovu, dokud nesouhlasí
    /// (řádek „Počet stran“ je jen u vícestránkových dokumentů a sám může počet stran změnit).
    /// </summary>
    public static RenderedPdf WithPageCount(Func<int, PdfLayout> compose)
    {
        var pages = 1;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var layout = compose(pages);
            if (layout.PageCount == pages) return new(layout.Build(), layout.SealArea);
            pages = layout.PageCount;
        }
        var last = compose(pages);
        return new(last.Build(), last.SealArea);
    }

    public static string Videos(int n) => n switch
    {
        1 => "1 videozáznam",
        >= 2 and <= 4 => $"{n} videozáznamy",
        _ => $"{n} videozáznamů",
    };
}
