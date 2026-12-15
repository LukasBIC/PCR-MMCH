using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>Údaje potvrzení o převzetí – bez osobních údajů přestupce (dokument dostává i PČR).</summary>
public record ReceiptData(
    string HandoverNumber,
    string CaseNumber,
    SnapshotParty Sender,
    SnapshotParty Recipient,
    DateTimeOffset SubmittedAt,
    DateTimeOffset ReceivedAt,
    string ReceivedByFullName,
    string ReceivedByUserName,
    string? EspisNumber,
    string ProtocolSha256,
    int AttachmentCount,
    long TotalBytes,
    string? DetailUrl);

/// <summary>
/// Potvrzení o převzetí (PDF) – vzniká jednou při převzetí MMCH, uloží se jen pro čtení a jeho SHA-256 se zapíše
/// k předání (trigger ho nedovolí změnit). Váže se na předávací protokol jeho SHA-256.
/// </summary>
public static class ReceiptPdf
{
    public static byte[] Render(ReceiptData d, BrandingOptions b, string appVersion, string? logoPath = null)
    {
        var pages = Compose(d, b, appVersion, logoPath, null).PageCount;
        return Compose(d, b, appVersion, logoPath, pages).Build();
    }

    private static PdfLayout Compose(ReceiptData d, BrandingOptions b, string appVersion, string? logoPath, int? pageCount)
    {
        var w = new PdfLayout();
        w.Builder.DocumentInformation.Title = $"Potvrzení o převzetí {d.HandoverNumber}";
        w.Builder.DocumentInformation.Subject = "Potvrzení o převzetí videozáznamů";
        w.Builder.DocumentInformation.Author = d.Recipient.Name;
        w.Builder.DocumentInformation.Creator = b.AppTitle;

        w.Header(logoPath, PdfTexts.Parties(b, d.Sender, d.Recipient), PdfTexts.Subtitle(b),
            PdfTexts.QrText(d.HandoverNumber, d.DetailUrl), d.HandoverNumber);
        w.Text("Potvrzení o převzetí videozáznamů", 16, bold: true);
        w.Space(2);
        w.Text($"K předání {d.HandoverNumber} · převzato {AppTime.FormatWithZone(d.ReceivedAt)}", 11);
        w.Space(10);

        w.Heading("Údaje o převzetí");
        w.KeyValue("Číslo předání", d.HandoverNumber);
        w.KeyValue($"Číslo jednací {d.Sender.ShortName}", d.CaseNumber);
        w.KeyValue("Předávající organizace", d.Sender.Name);
        w.KeyValue("Datum a čas odeslání", AppTime.FormatWithZone(d.SubmittedAt));
        w.KeyValue("Přebírající organizace", d.Recipient.Name);
        w.KeyValue("Převzal", $"{d.ReceivedByFullName} ({d.ReceivedByUserName})");
        w.KeyValue("Datum a čas převzetí", AppTime.FormatWithZone(d.ReceivedAt));
        w.KeyValue("Číslo eSPIS", string.IsNullOrWhiteSpace(d.EspisNumber) ? "neuvedeno při převzetí" : d.EspisNumber.Trim());
        w.KeyValue("Počet stran", (pageCount ?? 0).ToString());
        w.KeyValue("Přílohy", $"žádné – převzaté {PdfTexts.Videos(d.AttachmentCount)} (celkem {AppTime.FormatSize(d.TotalBytes)}) " +
                              "jsou uvedeny v předávacím protokolu");

        w.Heading("Vazba na předávací protokol");
        w.Text("SHA-256 předávacího protokolu:", 9, color: PdfLayout.Muted);
        w.Text(AppTime.GroupHash(d.ProtocolSha256), 9.5, bold: true);
        w.Space(4);
        w.Paragraph(
            $"Potvrzení se vztahuje k předávacímu protokolu {d.HandoverNumber} s uvedeným kontrolním součtem SHA-256. " +
            "Shodu lze ověřit výpočtem SHA-256 staženého souboru protokolu (např. příkazem sha256sum nebo Get-FileHash).", 8.5,
            color: PdfLayout.Muted);

        w.Heading("Prohlášení");
        w.Paragraph(
            $"{d.Recipient.Name} potvrzuje převzetí videozáznamů uvedených v předávacím protokolu {d.HandoverNumber} " +
            "v elektronické podobě prostřednictvím aplikace. Potvrzení bylo vytvořeno automaticky v okamžiku převzetí " +
            "a později se nemění; pozdější změny interní evidence se v něm neprojeví.", 9.5);
        w.SealPlaceholder(ProtocolPdf.SealLabel);

        w.Footers(page => $"Potvrzení o převzetí {d.HandoverNumber} · vygenerováno aplikací {b.AppTitle}, {appVersion} · strana {page.Number} / {page.Total}");
        return w;
    }
}
