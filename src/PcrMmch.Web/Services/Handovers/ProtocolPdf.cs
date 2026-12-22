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
    /// Sazba (od 0.10.0): hlavička s logem, pod ní bloky v jednom sloupci přes celou šířku – údaje o předání, předávající,
    /// údaje o případu, předané videozáznamy (tabulka; při velkém počtu pokračuje na dalších stranách se zopakovaným
    /// záhlavím) a prohlášení – oddělené mezerou 8 mm. Na poslední straně dole nad čarou zápatí vlevo QR kód (20 mm)
    /// a vpravo pečeť. Počet stran se neomezuje. Hodnoty běžným řezem, tučně jen titulek a nadpisy.
    /// </summary>
    internal static PdfLayout Compose(HandoverSnapshot s, BrandingOptions b, string appVersion, string? logoPath, int pageCount, SealStamp? stamp = null)
    {
        var w = new PdfLayout();
        w.Builder.DocumentInformation.Title = $"Předávací protokol {s.HandoverNumber}";
        w.Builder.DocumentInformation.Subject = "Předání videozáznamů";
        w.Builder.DocumentInformation.Author = s.Sender.Name;
        w.Builder.DocumentInformation.Creator = b.AppTitle;

        w.Header(logoPath, PdfTexts.Parties(b, s.Sender, s.Recipient), PdfTexts.Subtitle(b), "Předávací protokol videozáznamů");

        w.Section("Údaje o předání", first: true);
        w.KeyValue("Číslo předání", s.HandoverNumber);
        w.KeyValue("Odesláno", AppTime.FormatWithZone(s.SubmittedAt));
        w.KeyValue("Předává", s.Sender.Name);
        w.KeyValue("Přebírá", s.Recipient.Name);
        w.KeyValue("Přílohy", $"{PdfTexts.Files(s.Attachments)} ({AppTime.FormatSize(s.TotalBytes)}), seznam níže");
        if (!string.IsNullOrWhiteSpace(s.Antivirus))
            w.KeyValue("Antivirová kontrola", s.Antivirus);
        if (pageCount > 1) w.KeyValue("Počet stran", pageCount.ToString());

        var u = s.SubmittedBy;
        w.Section("Předávající");
        w.KeyValue("Jméno", $"{u.FullName} ({u.UserName})");
        if (s.Schema >= 2)
        {
            // Prázdná pole profilu se vynechají.
            foreach (var (key, value) in new[] { ("Útvar", u.Unit), ("Služební číslo", u.ServiceNumber), ("Telefon", u.Phone), ("E-mail", u.Email) })
                if (!string.IsNullOrWhiteSpace(value)) w.KeyValue(key, value.Trim());
        }

        w.Section("Údaje o případu");
        w.KeyValue("Číslo jednací", s.Case.CaseNumber);
        if (s.Case.OffenseKind is { } kind)
            w.KeyValue("Druh přestupku", CaseDisplay.KindLabel(kind));
        w.KeyValue("Název případu", s.Case.Title);
        if (s.Schema >= 3 && s.Case.AllOffenders is { Count: 1 } one)
        {
            w.KeyValue("Přestupce", CaseDisplay.OffenderName(one[0].Surname, one[0].GivenName));
            if (one[0].BirthDate is { } born)
                w.KeyValue("Datum narození", AppTime.FormatDate(born));
        }
        else if (s.Schema >= 3 && s.Case.AllOffenders is { Count: > 1 } many)
        {
            for (var i = 0; i < many.Count; i++)
                w.KeyValue($"Přestupce {i + 1}", CaseDisplay.OffenderFull(many[i].Surname, many[i].GivenName, many[i].BirthDate));
        }
        else
            w.KeyValue("Přestupce", s.Case.OffenderInfo);
        if (!string.IsNullOrWhiteSpace(s.Case.Description))
            w.KeyValue("Popis případu", s.Case.Description.Trim());
        if (s.Case.ShredDate is { } shred)
            w.KeyValue("Datum skartace", AppTime.FormatDate(shred));
        else
            w.KeyValue("Rok skartace", s.Case.ShredYear.ToString());
        if (!string.IsNullOrWhiteSpace(s.Purpose))
            w.KeyValue("Účel a právní základ", s.Purpose.Trim());

        w.Section($"{(s.HasArchives ? "Předané soubory" : "Předané videozáznamy")} ({s.Attachments.Count}, celkem {AppTime.FormatSize(s.TotalBytes)})", keepWith: 90);
        var rows = s.Attachments.Select((a, i) =>
        {
            var name = new List<PdfLayout.Run>
            {
                new(a.OriginalFileName),
                new(AppTime.GroupHash(a.Sha256), 7.5, Color: PdfLayout.Muted),   // 7,5 pt = na jeden řádek; popis nese záhlaví sloupce
            };
            var extra = string.Join(" · ", new[]
            {
                string.IsNullOrWhiteSpace(a.RecordingSource) ? null : $"Zdroj: {a.RecordingSource.Trim()}",
                string.IsNullOrWhiteSpace(a.Note) ? null : $"Poznámka: {a.Note.Trim()}",
            }.OfType<string>());
            if (extra.Length > 0) name.Add(new(extra, PdfLayout.Small));
            var duration = a.IsArchive ? "ZIP" : a.IsDav && a.DurationSeconds is null ? "DAV" : s.Schema < 2 || a.DurationSeconds is null ? "—"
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
        w.Table([("č.", 4, false), ("Název souboru a SHA-256", 65.5, false), ("Velikost", 9.5, true), ("Délka", 9, true), ("Pořízeno", 12, false)], rows);

        w.DeclarationAndSeal("Prohlášení",
        [
            new("Údaje odpovídají neměnnému snímku z okamžiku odeslání, integritu souborů ověří SHA-256. " +
                $"Převzetí potvrzuje {s.Recipient.ShortName} v aplikaci. Obsahuje osobní údaje."),
        ], SealLabel, stamp, PdfTexts.QrText(s.HandoverNumber, s.DetailUrl), "Detail předání v aplikaci");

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

    /// <summary>
    /// Obsah QR: krátký odkaz /p/&lt;číslo předání&gt; (je-li nastavena veřejná adresa), jinak jen číslo předání.
    /// Krátký obsah = méně modulů = čitelnější kód.
    /// </summary>
    public static string QrText(string number, string? url) => url ?? number;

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
            if (layout.PageCount == pages) return new(layout.Build(), layout.SealArea, layout.QrArea, layout.QrPage);
            pages = layout.PageCount;
        }
        var last = compose(pages);
        return new(last.Build(), last.SealArea, last.QrArea, last.QrPage);
    }

    /// <summary>„2 videozáznamy“, „1 videozáznam a 1 archiv ZIP“, „3 archivy ZIP“.</summary>
    public static string Files(IReadOnlyList<SnapshotAttachment> files)
    {
        var zips = files.Count(a => a.IsArchive);
        var videos = files.Count - zips;
        if (zips == 0) return Videos(videos);
        var z = zips switch { 1 => "1 archiv ZIP", >= 2 and <= 4 => $"{zips} archivy ZIP", _ => $"{zips} archivů ZIP" };
        return videos == 0 ? z : $"{Videos(videos)} a {z}";
    }

    public static string Videos(int n) => n switch
    {
        1 => "1 videozáznam",
        >= 2 and <= 4 => $"{n} videozáznamy",
        _ => $"{n} videozáznamů",
    };
}
