using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Pages;

/// <summary>Rozcestník podle role. Funkce případů přibudou v dalších krocích (CLAUDE.md bod 7.4–7.8).</summary>
public class IndexModel(AppDbContext db) : PageModel
{
    public string? Role { get; private set; }
    public Dictionary<string, int> UsersByRole { get; private set; } = [];
    public int ActiveUsers { get; private set; }

    public async Task OnGetAsync()
    {
        Role = Roles.All.FirstOrDefault(User.IsInRole);
        if (Role == Roles.Admin)
        {
            // Administrátor vidí jen provozní údaje, ne obsah případů.
            UsersByRole = await (from ur in db.UserRoles
                                 join r in db.Roles on ur.RoleId equals r.Id
                                 group ur by r.Name into g
                                 select new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key!, x => x.Count);
            ActiveUsers = await db.Users.CountAsync(u => u.IsActive);
        }
    }
}
