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
    public static byte[] Render(ReceiptData d, BrandingOptions b, string appVersion, string? logoPath = null) =>
        RenderSealable(d, b, appVersion, logoPath, null).Bytes;

    public static RenderedPdf RenderSealable(ReceiptData d, BrandingOptions b, string appVersion, string? logoPath, SealStamp? stamp) =>
        PdfTexts.WithPageCount(pages => Compose(d, b, appVersion, logoPath, pages, stamp));

    private static PdfLayout Compose(ReceiptData d, BrandingOptions b, string appVersion, string? logoPath, int pageCount, SealStamp? stamp)
    {
        var w = new PdfLayout();
        w.Builder.DocumentInformation.Title = $"Potvrzení o převzetí {d.HandoverNumber}";
        w.Builder.DocumentInformation.Subject = "Potvrzení o převzetí videozáznamů";
        w.Builder.DocumentInformation.Author = d.Recipient.Name;
        w.Builder.DocumentInformation.Creator = b.AppTitle;

        w.Header(logoPath, PdfTexts.Parties(b, d.Sender, d.Recipient), PdfTexts.Subtitle(b),
            PdfTexts.QrText(d.HandoverNumber, d.DetailUrl), d.HandoverNumber);
        w.Text("Potvrzení o převzetí videozáznamů", 15, bold: true);

        w.Columns(150,
            () =>
            {
                w.Heading("Údaje o převzetí");
                w.KeyValue("Číslo předání", d.HandoverNumber);
                w.KeyValue($"Číslo jednací {d.Sender.ShortName}", d.CaseNumber);
                w.KeyValue("Převzal", $"{d.ReceivedByFullName} ({d.ReceivedByUserName})");
                w.KeyValue("Převzato", AppTime.FormatWithZone(d.ReceivedAt));
                w.KeyValue("Číslo eSPIS", string.IsNullOrWhiteSpace(d.EspisNumber) ? "neuvedeno při převzetí" : d.EspisNumber.Trim());
            },
            () =>
            {
                w.Heading("Předání");
                w.KeyValue("Předává", d.Sender.Name);
                w.KeyValue("Odesláno", AppTime.FormatWithZone(d.SubmittedAt));
                w.KeyValue("Přebírá", d.Recipient.Name);
                if (pageCount > 1) w.KeyValue("Počet stran", pageCount.ToString());
                w.KeyValue("Videozáznamy", $"{PdfTexts.Videos(d.AttachmentCount)} ({AppTime.FormatSize(d.TotalBytes)}), seznam v předávacím protokolu");
            });

        w.Heading("Vazba na předávací protokol");
        w.KeyValue("SHA-256 protokolu", AppTime.GroupHash(d.ProtocolSha256));
        w.Paragraph($"Shodu ověří výpočet SHA-256 souboru protokolu {d.HandoverNumber} (např. sha256sum nebo Get-FileHash).",
            PdfLayout.Body, color: PdfLayout.Muted);

        w.TextBesideSeal("Prohlášení",
        [
            new($"{d.Recipient.Name} potvrzuje elektronické převzetí videozáznamů uvedených v předávacím protokolu {d.HandoverNumber}. " +
                "Potvrzení vzniklo automaticky při převzetí a později se nemění."),
        ], ProtocolPdf.SealLabel, stamp);

        w.Footers(page => $"Potvrzení o převzetí {d.HandoverNumber} · vygenerováno aplikací {b.AppTitle}, {appVersion} · strana {page.Number} / {page.Total}");
        return w;
    }
}
