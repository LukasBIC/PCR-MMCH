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

    private static IHtmlContent Tag((string Text, string Css, string Icon) s)
    {
        var sb = new HtmlContentBuilder();
        sb.AppendHtml($"<span class=\"tag {s.Css}\">");
        sb.AppendHtml(Icons.Get(s.Icon));
        sb.AppendHtml(" " + HtmlEncoder.Default.Encode(s.Text) + "</span>");
        return sb;
    }
}
