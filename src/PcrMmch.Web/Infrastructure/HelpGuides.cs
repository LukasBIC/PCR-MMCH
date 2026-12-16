using Microsoft.Extensions.Options;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Infrastructure;

/// <summary>
/// Obrázkové PDF návody pro jednotlivé role (generuje deploy/tools/navody, viz docs/NAVODY.md).
/// Stahují se jen přes /Napoveda/Navod/{role} a jen uživatelem dané role – ostatním 404.
/// </summary>
public static class HelpGuides
{
    public const string BundledDir = "Help";

    /// <summary>Role → (adresa, název souboru).</summary>
    public static readonly IReadOnlyDictionary<string, string> Slugs = new Dictionary<string, string>
    {
        [Roles.Pcr] = "pcr",
        [Roles.Mmch] = "mmch",
        [Roles.Admin] = "admin",
    };

    public static string FileName(string slug) => $"navod-{slug}.pdf";

    /// <summary>
    /// Název staženého souboru: Navod-&lt;role&gt;-v&lt;verze&gt;.pdf, např. Navod-PCR-v0.11.1.pdf. Zkratky organizací
    /// z brandingu (jiné město = jiné zkratky) bez diakritiky a jen písmena/číslice; administrátor = „Admin“.
    /// </summary>
    public static string DownloadName(string role, BrandingOptions b)
    {
        var label = role switch
        {
            Roles.Pcr => Ascii(b.SenderShort),
            Roles.Mmch => Ascii(b.RecipientShort),
            _ => "",
        };
        if (label.Length == 0) label = role == Roles.Admin ? "Admin" : Slugs.GetValueOrDefault(role, "role").ToUpperInvariant();
        return $"Navod-{label}-v{Ascii(AppVersion.Version, keepDots: true)}.pdf";
    }

    private static string Ascii(string? s, bool keepDots = false)
    {
        var d = (s ?? "").Normalize(System.Text.NormalizationForm.FormD);
        return new string(d.Where(c => char.IsAsciiLetterOrDigit(c) || (keepDots && (c == '.' || c == '-'))).ToArray());
    }

    public static string Url(string role) => $"/Napoveda/Navod/{Slugs[role]}";

    /// <summary>Cesta k návodu role, nebo null, když soubor neexistuje.</summary>
    public static string? Find(HelpOptions help, string role)
    {
        if (!Slugs.TryGetValue(role, out var slug)) return null;
        var dirs = new[] { help.GuidesPath, Path.Combine(AppContext.BaseDirectory, BundledDir) };
        return dirs.Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.Combine(d!, FileName(slug)))
            .FirstOrDefault(File.Exists);
    }

    public static void MapHelpGuides(this WebApplication app) =>
        app.MapGet("/Napoveda/Navod/{slug}", (string slug, HttpContext ctx, IOptions<HelpOptions> help, IOptions<BrandingOptions> branding) =>
        {
            var role = Slugs.FirstOrDefault(kv => kv.Value == slug).Key;
            // Návod jen pro vlastní roli: cizí nebo neznámá role = 404 (neprozrazuje, co existuje).
            if (role is null || !ctx.User.IsInRole(role) || Find(help.Value, role) is not { } path)
                return Results.NotFound();
            ctx.Response.Headers.CacheControl = "private, no-cache";
            return Results.File(path, "application/pdf", DownloadName(role, branding.Value), enableRangeProcessing: false);
        }).RequireAuthorization();
}
