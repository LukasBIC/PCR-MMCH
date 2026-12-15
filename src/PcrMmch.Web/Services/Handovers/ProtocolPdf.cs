using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Předávací protokol PDF generovaný ze snímku předání (jen při odeslání; uložené protokoly se nikdy nepřegenerovávají).
/// Snímek schématu 1 se vykreslí bez nových částí (profil předávajícího, účel, údaje o záznamech).
/// </summary>
public static class ProtocolPdf
{
    public const string SealLabel = "Místo pro elektronickou pečeť";

    public static byte[] Render(HandoverSnapshot s, BrandingOptions b, string appVersion, string? logoPath = null)
    {
        // Dva průchody: v prvním se zjistí počet stran pro údaj „Počet stran“ (číslice mají stejnou šířku).
        var pages = Compose(s, b, appVersion, logoPath, null).PageCount;
        return Compose(s, b, appVersion, logoPath, pages).Build();
    }

    internal static PdfLayout Compose(HandoverSnapshot s, BrandingOptions b, string appVersion, string? logoPath, int? pageCount)
    {
        var w = new PdfLayout();
        w.Builder.DocumentInformation.Title = $"Předávací protokol {s.HandoverNumber}";
        w.Builder.DocumentInformation.Subject = "Předání videozáznamů";
        w.Builder.DocumentInformation.Author = s.Sender.Name;
        w.Builder.DocumentInformation.Creator = b.AppTitle;

        w.Header(logoPath, PdfTexts.Parties(b, s.Sender, s.Recipient), PdfTexts.Subtitle(b),
            PdfTexts.QrText(s.HandoverNumber, s.DetailUrl), s.HandoverNumber);
        w.Text("Předávací protokol videozáznamů", 16, bold: true);
        w.Space(2);
        w.Text($"Číslo předání {s.HandoverNumber} · {AppTime.FormatWithZone(s.SubmittedAt)}", 11);
        w.Space(10);

        w.Heading("Údaje o předání");
        w.KeyValue("Číslo předání", s.HandoverNumber);
        w.KeyValue("Datum a čas odeslání", AppTime.FormatWithZone(s.SubmittedAt));
        w.KeyValue("Předávající organizace", s.Sender.Name);
        w.KeyValue("Přebírající organizace", s.Recipient.Name);
        w.KeyValue("Počet stran", (pageCount ?? 0).ToString());
        w.KeyValue("Přílohy", $"{PdfTexts.Videos(s.Attachments.Count)}, celkem {AppTime.FormatSize(s.TotalBytes)} – předáno elektronicky, " +
                              "seznam v části Předané videozáznamy");

        var u = s.SubmittedBy;
        w.Heading("Předávající");
        w.KeyValue("Jméno a příjmení", $"{u.FullName} ({u.UserName})");
        if (s.Schema >= 2)
        {
            w.KeyValue("Útvar", PdfTexts.OrDash(u.Unit));
            w.KeyValue("Služební číslo", PdfTexts.OrDash(u.ServiceNumber));
            w.KeyValue("Telefon", PdfTexts.OrDash(u.Phone));
            w.KeyValue("E-mail", PdfTexts.OrDash(u.Email));
        }

        if (!string.IsNullOrWhiteSpace(s.Purpose))
        {
            w.Heading("Účel a právní základ");
            w.Paragraph(s.Purpose, 9.5);
        }

        w.Heading("Údaje o případu");
        w.KeyValue("Číslo jednací", s.Case.CaseNumber);
        if (s.Case.OffenseKind is { } kind)
            w.KeyValue("Druh přestupku", CaseDisplay.KindLabel(kind));
        w.KeyValue("Název případu", s.Case.Title);
        w.KeyValue("Přestupce", s.Case.OffenderInfo);
        w.KeyValue("Popis případu", PdfTexts.OrDash(s.Case.Description));
        w.KeyValue("Rok skartace", s.Case.ShredYear.ToString());

        w.Heading($"Předané videozáznamy ({s.Attachments.Count}, celkem {AppTime.FormatSize(s.TotalBytes)})", keepWith: 110);
        var n = 1;
        foreach (var a in s.Attachments)
        {
            w.KeepTogether(70);
            w.Text($"{n++}. {a.OriginalFileName}", 9, bold: true);
            var line = $"Velikost: {AppTime.FormatSize(a.SizeBytes)} ({a.SizeBytes.ToString("N0", AppTime.Culture)} B) · typ {a.ContentType}";
            if (s.Schema >= 2)
                line += $" · délka {(a.DurationSeconds is null ? "neuvedena" : AppTime.FormatDuration(a.DurationSeconds) + (a.DurationManual ? " (zadáno ručně)" : ""))}";
            w.Text(line, 8, color: PdfLayout.Muted, indent: 12);
            if (a.RecordedAt is not null || !string.IsNullOrWhiteSpace(a.RecordingSource))
                w.Text($"Pořízeno: {(a.RecordedAt is null ? "—" : AppTime.FormatWithZone(a.RecordedAt))} · místo/zdroj: {PdfTexts.OrDash(a.RecordingSource)}",
                    8, indent: 12);
            if (!string.IsNullOrWhiteSpace(a.Note))
                w.Text($"Poznámka: {a.Note}", 8, indent: 12);
            w.Text($"SHA-256: {AppTime.GroupHash(a.Sha256)}", 8, indent: 12);
            w.Space(4);
        }

        w.Heading("Prohlášení");
        w.Paragraph(
            "Odesláním byly údaje i videozáznamy uzamčeny pro předávající organizaci. Údaje v tomto protokolu odpovídají " +
            "neměnnému snímku uloženému v aplikaci v okamžiku odeslání. Integritu souborů lze ověřit kontrolním součtem SHA-256. " +
            $"Převzetí potvrzuje {s.Recipient.ShortName} samostatně v aplikaci (potvrzení o převzetí).", 9.5);
        w.Space(6);
        w.Paragraph("Protokol obsahuje osobní údaje – nakládejte s ním podle interních pravidel ochrany osobních údajů.", 8, color: PdfLayout.Muted);
        w.SealPlaceholder(SealLabel);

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

    public static string Videos(int n) => n switch
    {
        1 => "1 videozáznam",
        >= 2 and <= 4 => $"{n} videozáznamy",
        _ => $"{n} videozáznamů",
    };
}
