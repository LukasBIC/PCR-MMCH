using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Infrastructure;

public record NavItem(string Href, string Label, string Icon)
{
    public bool Matches(string path) =>
        Href == "/"
            ? path == "/" || path.Equals("/Index", StringComparison.OrdinalIgnoreCase)
            : path.Equals(Href, StringComparison.OrdinalIgnoreCase)
              || path.StartsWith(Href + "/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Položky postranního menu podle role. Obsahuje jen existující stránky.
/// Menu je jen pohodlí – oprávnění se vynucují na serveru u každé stránky.
/// </summary>
public static class Navigation
{
    public const string PcrNewCase = "/Pcr/Cases/New";
    public const string PcrCases = "/Pcr/Cases";
    public const string MmchCases = "/Mmch/Cases";
    public const string AdminUsers = "/Admin/Users";

    public static IReadOnlyList<NavItem> For(string? role, BrandingOptions b) => role switch
    {
        Roles.Admin =>
        [
            new("/", "Správa systému", "dashboard"),
            new(AdminUsers, "Uživatelé a role", "users"),
            new("/Admin/Audit", "Auditní log", "audit"),
            new("/Admin/Retention", "Skartační přehled", "archive"),
            new("/Admin/Outbox", "Fronta avíz", "mail"),
        ],
        Roles.Pcr =>
        [
            new("/", "Přehled případů", "dashboard"),
            new(PcrNewCase, "Nové předání", "plus"),
            new(PcrCases, "Historie předání", "history"),
        ],
        Roles.Mmch =>
        [
            new("/", $"Přehled {b.RecipientShort}", "dashboard"),
            new(MmchCases, "Přijaté případy", "folder"),
        ],
        _ => [],
    };

    /// <summary>Aktivní je položka s nejdelší odpovídající cestou (Nové předání vs. Historie předání).</summary>
    public static NavItem? Active(IEnumerable<NavItem> items, string path) =>
        items.Where(i => i.Matches(path)).MaxBy(i => i.Href.Length);
}
