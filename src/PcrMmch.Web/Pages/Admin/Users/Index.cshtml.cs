using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Pages.Admin.Users;

public record UserRow(Guid Id, string UserName, string FullName, string? Email, string? Role, bool IsActive,
    bool MustChangePassword, bool LockedOut, DateTimeOffset? LastLoginAt, Domain.MmchGroups MmchGroups = Domain.MmchGroups.None);

public class IndexModel(AppDbContext db, TimeProvider time) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Role { get; set; }
    public IReadOnlyList<UserRow> Users { get; private set; } = [];
    /// <summary>Anonymizované (smazané s vazbami) účty se v seznamu nezobrazují, jen jejich počet.</summary>
    public int DeletedCount { get; private set; }

    public async Task OnGetAsync()
    {
        var now = time.GetUtcNow();
        DeletedCount = await db.Users.CountAsync(u => u.DeletedAt != null);
        var q = from u in db.Users
                where u.DeletedAt == null
                let role = (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == u.Id select r.Name).FirstOrDefault()
                select new { u, role };
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var like = "%" + Q.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            q = q.Where(x => EF.Functions.ILike(x.u.UserName!, like) || EF.Functions.ILike(x.u.FullName, like) || EF.Functions.ILike(x.u.Email ?? "", like));
        }
        if (!string.IsNullOrEmpty(Role))
            q = q.Where(x => x.role == Role);
        Users = await q.OrderBy(x => x.u.UserName)
            .Select(x => new UserRow(x.u.Id, x.u.UserName!, x.u.FullName, x.u.Email, x.role, x.u.IsActive, x.u.MustChangePassword,
                x.u.LockoutEnd != null && x.u.LockoutEnd > now, x.u.LastLoginAt, x.u.MmchGroups))
            .Take(500).ToListAsync();
    }

    public static string RoleLabel(string? role, BrandingOptions b) => role switch
    {
        Domain.Roles.Admin => "Administrátor",
        Domain.Roles.Pcr => $"Uživatel {b.SenderShort}",
        Domain.Roles.Mmch => $"Uživatel {b.RecipientShort}",
        _ => "bez role",
    };
}
