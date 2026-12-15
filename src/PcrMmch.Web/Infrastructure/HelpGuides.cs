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
        app.MapGet("/Napoveda/Navod/{slug}", (string slug, HttpContext ctx, IOptions<HelpOptions> help) =>
        {
            var role = Slugs.FirstOrDefault(kv => kv.Value == slug).Key;
            // Návod jen pro vlastní roli: cizí nebo neznámá role = 404 (neprozrazuje, co existuje).
            if (role is null || !ctx.User.IsInRole(role) || Find(help.Value, role) is not { } path)
                return Results.NotFound();
            ctx.Response.Headers.CacheControl = "private, no-cache";
            return Results.File(path, "application/pdf", FileName(slug), enableRangeProcessing: false);
        }).RequireAuthorization();
}
