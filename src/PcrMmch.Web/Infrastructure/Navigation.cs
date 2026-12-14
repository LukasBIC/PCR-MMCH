using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Infrastructure;

public record NavItem(string Href, string Label, string Icon)
{
    public bool IsActive(string path) =>
        Href == "/" ? path == "/" || path.Equals("/Index", StringComparison.OrdinalIgnoreCase)
                    : path.StartsWith(Href, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Položky postranního menu podle role. Obsahuje jen existující stránky; další přibudou s funkcemi
/// (případy PČR, přijaté případy MMCH, uživatelé, audit, skartace).
/// Menu je jen pohodlí – oprávnění se vynucují na serveru u každé stránky.
/// </summary>
public static class Navigation
{
    public static IReadOnlyList<NavItem> For(string? role, BrandingOptions b) => role switch
    {
        Roles.Admin => [new("/", "Správa systému", "dashboard")],
        Roles.Pcr => [new("/", "Přehled případů", "dashboard")],
        Roles.Mmch => [new("/", $"Přehled {b.RecipientShort}", "dashboard")],
        _ => [],
    };
}
