using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Infrastructure;

/// <summary>Jednotné zobrazení stavu případu a příloh (štítky jako v prototypu).</summary>
public static class CaseDisplay
{
    public static (string Text, string Css, string Icon) Status(Case c, BrandingOptions b) =>
        c.PurgedAt is not null ? ("Skartováno", "red", "lock")
        : c.Status switch
        {
            CaseStatus.Draft => ("Rozpracováno", "gray", "file"),
            CaseStatus.Submitted => ("Odesláno · nepřevzato", "blue", "mail"),
            CaseStatus.Received => ($"Převzato {b.RecipientShort}", "green", "check"),
            _ => (c.Status.ToString(), "gray", "info"),
        };

    public static IHtmlContent StatusTag(Case c, BrandingOptions b) => Tag(Status(c, b));

    public static IHtmlContent AttachmentTag(Attachment a) => Tag(a.Status switch
    {
        AttachmentStatus.Complete => ("Nahráno", "green", "check"),
        AttachmentStatus.Uploading => ("Nahrává se", "amber", "upload"),
        AttachmentStatus.Failed => ("Nahrávání selhalo", "red", "warning"),
        _ => (a.Status.ToString(), "gray", "info"),
    });

    /// <summary>Název druhu přestupku pro UI, PDF a export.</summary>
    /// <summary>Stav antivirové kontroly (jen u dokončeného nahrání).</summary>
    public static IHtmlContent ScanTag(Attachment a) => a.Status != AttachmentStatus.Complete ? HtmlString.Empty : Tag(ScanState(a));

    public static (string Text, string Css, string Icon) ScanState(Attachment a) => a.ScanStatus switch
    {
        ScanStatus.Pending => ("Kontroluje se", "amber", "shield"),
        ScanStatus.Clean => ("Čistý", "green", "shield"),
        ScanStatus.Infected => ("Zavirovaný", "red", "warning"),
        ScanStatus.Error => ("Chyba kontroly", "red", "warning"),
        _ => ("Nekontrolováno", "gray", "shield"),
    };

    /// <summary>Nález srozumitelně: „Eicar-Test-Signature“ / „šifrovaný archiv – obsah nejde zkontrolovat (Heuristics.Encrypted.Zip)“.</summary>
    public static string ScanFinding(Attachment a) =>
        a.ScanResult is not { Length: > 0 } r ? "nález"
        : Services.Antivirus.ZipInspector.Describe(r) is { } d ? $"{d} – {r}" : r;

    public static string FileIcon(Attachment a) => a.IsArchive ? "archive" : "video";

    public static string KindLabel(OffenseKind k) => k switch
    {
        OffenseKind.Traffic => "Dopravní",
        OffenseKind.General => GeneralLabel,
        _ => "Neurčeno",
    };

    /// <summary>Název druhu „obecný“ (interní kód <see cref="OffenseKind.General"/> a slug „obecny“ zůstávají).</summary>
    public const string GeneralLabel = "Obecný a ostatní";

    /// <summary>
    /// Datum skartace rozpracovaného případu pro PČR: „d. M. yyyy (určí se při odeslání)“ – odhad při odeslání dnes,
    /// skutečné datum = datum odeslání + Shred:DefaultYears.
    /// </summary>
    public static string PendingShredDate(TimeProvider time, ShredOptions o) =>
        $"{AppTime.FormatDate(AppTime.ShredDateAfterYears(time.GetUtcNow(), o.DefaultYears))} (určí se při odeslání)";

    /// <summary>Počet let slovy: „1 rok“, „3 roky“, „5 let“.</summary>
    public static string Years(int n) => n + (n == 1 ? " rok" : n is >= 2 and <= 4 ? " roky" : " let");

    /// <summary>Přestupce jednotně „PŘÍJMENÍ Jméno“ (příjmení velkými písmeny, jméno jak bylo zadáno).</summary>
    public static string OffenderName(string? surname, string? givenName)
    {
        var s = (surname ?? "").Trim().ToUpper(AppTime.Culture);
        var g = (givenName ?? "").Trim();
        return g.Length == 0 ? s : s.Length == 0 ? g : $"{s} {g}";
    }

    /// <summary>Přestupce včetně data narození: „NOVÁK Jan, nar. 1. 2. 1990“.</summary>
    public static string OffenderFull(string? surname, string? givenName, DateOnly? born) =>
        OffenderName(surname, givenName) + (born is { } b ? $", nar. {AppTime.FormatDate(b)}" : "");

    /// <summary>Pro přehledy: první přestupce a „a další N“ (prázdné = „—“).</summary>
    public static string OffendersShort(IReadOnlyList<CaseOffender> offenders) =>
        offenders.Count == 0 ? "—" : offenders[0].Name + (offenders.Count > 1 ? $" a další {offenders.Count - 1}" : "");

    /// <summary>„a další N“ (pro přehledy s oddělenou první osobou); prázdné, je-li přestupce jen jeden.</summary>
    public static string MoreOffenders(int count) => count > 1 ? $"a další {count - 1}" : "";

    /// <summary>Řádky pro detail: jeden přestupce = „Přestupce“ + „Datum narození“ (jako dosud), více = „Přestupce 1…N“.</summary>
    public static IEnumerable<(string Label, string Value)> OffenderRows(IReadOnlyList<CaseOffender> offenders)
    {
        if (offenders.Count <= 1)
        {
            var o = offenders.FirstOrDefault();
            yield return ("Přestupce", o?.Name ?? "—");
            yield return ("Datum narození", BirthDate(o?.BirthDate));
            yield break;
        }
        for (var i = 0; i < offenders.Count; i++)
            yield return ($"Přestupce {i + 1}", OffenderFull(offenders[i].Surname, offenders[i].GivenName, offenders[i].BirthDate));
    }

    /// <summary>Hodnota pro URL filtru (dopravni / obecny / neurceno).</summary>
    public static string KindSlug(OffenseKind k) => k switch
    {
        OffenseKind.Traffic => "dopravni",
        OffenseKind.General => "obecny",
        _ => "neurceno",
    };

    public static OffenseKind? KindFromSlug(string? s) => s switch
    {
        "dopravni" => OffenseKind.Traffic,
        "obecny" => OffenseKind.General,
        "neurceno" => OffenseKind.Unspecified,
        _ => null,
    };

    public static IHtmlContent KindTag(OffenseKind k, string? suffix = null) => Tag(k switch
    {
        OffenseKind.Traffic => ("Dopravní" + suffix, "blue", "file"),
        OffenseKind.General => (GeneralLabel + suffix, "green", "file"),
        _ => ("Neurčeno" + suffix, "amber", "warning"),
    });

    /// <summary>Název skupiny MMCH.</summary>
    public static string GroupLabel(MmchGroups g) => g switch
    {
        MmchGroups.Traffic => "Dopravní přestupky",
        MmchGroups.General => "Obecné a ostatní přestupky",
        _ => g.ToString(),
    };

    /// <summary>Skupiny uživatele jako text („Dopravní přestupky, Obecné a ostatní přestupky“, „bez skupiny“).</summary>
    public static string GroupsLabel(MmchGroups g) =>
        g == MmchGroups.None ? "bez skupiny"
        : string.Join(", ", new[] { MmchGroups.Traffic, MmchGroups.General }.Where(x => g.HasFlag(x)).Select(GroupLabel));

    /// <summary>Datum narození pro UI a PDF („—“ = neuvedeno).</summary>
    public static string BirthDate(DateOnly? d) => d is null ? "—" : AppTime.FormatDate(d);

    private static IHtmlContent Tag((string Text, string Css, string Icon) s)
    {
        var sb = new HtmlContentBuilder();
        sb.AppendHtml($"<span class=\"tag {s.Css}\">");
        sb.AppendHtml(Icons.Get(s.Icon));
        sb.AppendHtml(" " + HtmlEncoder.Default.Encode(s.Text) + "</span>");
        return sb;
    }
}
