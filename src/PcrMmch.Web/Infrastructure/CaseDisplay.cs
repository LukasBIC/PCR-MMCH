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
    public static string KindLabel(OffenseKind k) => k switch
    {
        OffenseKind.Traffic => "Dopravní",
        OffenseKind.General => "Obecný",
        _ => "Neurčeno",
    };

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
        OffenseKind.General => ("Obecný" + suffix, "green", "file"),
        _ => ("Neurčeno" + suffix, "amber", "warning"),
    });

    /// <summary>Název skupiny MMCH.</summary>
    public static string GroupLabel(MmchGroups g) => g switch
    {
        MmchGroups.Traffic => "Dopravní přestupky",
        MmchGroups.General => "Obecné přestupky",
        _ => g.ToString(),
    };

    /// <summary>Skupiny uživatele jako text („Dopravní přestupky, Obecné přestupky“, „bez skupiny“).</summary>
    public static string GroupsLabel(MmchGroups g) =>
        g == MmchGroups.None ? "bez skupiny"
        : string.Join(", ", new[] { MmchGroups.Traffic, MmchGroups.General }.Where(x => g.HasFlag(x)).Select(GroupLabel));

    private static IHtmlContent Tag((string Text, string Css, string Icon) s)
    {
        var sb = new HtmlContentBuilder();
        sb.AppendHtml($"<span class=\"tag {s.Css}\">");
        sb.AppendHtml(Icons.Get(s.Icon));
        sb.AppendHtml(" " + HtmlEncoder.Default.Encode(s.Text) + "</span>");
        return sb;
    }
}
