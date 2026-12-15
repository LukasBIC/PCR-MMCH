using Microsoft.AspNetCore.Mvc;

namespace PcrMmch.Web.Infrastructure;

/// <summary>
/// Návratové adresy po přihlášení (ReturnUrl): jen lokální cesty; stránky účtu (přihlášení, odepřený přístup, odhlášení)
/// se jako cíl nepoužijí – „Přístup odepřen“ se rozbalí na stránku, ke které přístup chyběl.
/// </summary>
public static class ReturnUrls
{
    public static string? Normalize(string? url, IUrlHelper helper)
    {
        for (var depth = 0; depth < 3 && url is not null; depth++)
        {
            if (!helper.IsLocalUrl(url) || url.StartsWith("//") || url.StartsWith("/\\"))
                return null;
            var path = url.Split('?', '#')[0];
            if (path.Equals("/Account/AccessDenied", StringComparison.OrdinalIgnoreCase))
            {
                url = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Contains('?') ? url[url.IndexOf('?')..] : "")
                    .TryGetValue("ReturnUrl", out var inner) ? inner.ToString() : null;
                continue;
            }
            return path.StartsWith("/Account/", StringComparison.OrdinalIgnoreCase) ? null : url;
        }
        return null;
    }

    /// <summary>Role, pro kterou je část aplikace určena (podle složky stránky), nebo null.</summary>
    public static string? RequiredRole(string url)
    {
        var path = url.Split('?', '#')[0];
        foreach (var (prefix, role) in new[] { ("/Mmch", Domain.Roles.Mmch), ("/Pcr", Domain.Roles.Pcr), ("/Admin", Domain.Roles.Admin) })
            if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                return role;
        return null;
    }
}
