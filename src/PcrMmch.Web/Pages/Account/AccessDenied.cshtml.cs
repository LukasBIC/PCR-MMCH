using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

/// <summary>
/// Odepřený přístup podle role. Stránka se ověřuje při každém načtení: když je mezitím přihlášen uživatel s potřebnou
/// rolí (např. stará záložka po přihlášení jiného uživatele), přesměruje na původní stránku a nic nezapisuje.
/// Nepřihlášeného pošle na přihlášení. Jinak zapíše odepření a nabídne přihlášení jiného uživatele.
/// </summary>
public class AccessDeniedModel(AuditService audit, IOptions<BrandingOptions> branding) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    /// <summary>Lokální cíl, na který se po přihlášení jiného uživatele vrátí (null = přehled).</summary>
    public string? Target { get; private set; }
    public string? CurrentUser { get; private set; }
    public string? CurrentRole { get; private set; }
    /// <summary>Pro koho je stránka určena („uživatele MMCH“), null = neznámo.</summary>
    public string? IntendedFor { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Target = ReturnUrls.Normalize(ReturnUrl, Url);
        var required = Target is null ? null : ReturnUrls.RequiredRole(Target);

        if (User.Identity?.IsAuthenticated != true)
            return Target is null ? Page() : LocalRedirect("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(Target));
        if (required is not null && User.IsInRole(required))
            return LocalRedirect(Target!);

        // Zaznamenáme jen cestu (bez query stringu), délku omezíme.
        var path = Target?.Split('?')[0];
        if (path is { Length: > 200 }) path = path[..200];
        await audit.WriteAsync(AuditService.Actions.AccessDenied, target: path, success: false);

        var b = branding.Value;
        var name = User.FindFirstValue(AppClaims.FullName);
        CurrentUser = string.IsNullOrWhiteSpace(name) ? User.Identity.Name : $"{name} ({User.Identity.Name})";
        CurrentRole = Pages.Admin.Users.IndexModel.RoleLabel(Roles.All.FirstOrDefault(User.IsInRole), b);
        IntendedFor = required switch
        {
            Roles.Admin => "administrátora",
            Roles.Pcr => $"uživatele {b.SenderShort}",
            Roles.Mmch => $"uživatele {b.RecipientShort}",
            _ => null,
        };
        return Page();
    }
}
