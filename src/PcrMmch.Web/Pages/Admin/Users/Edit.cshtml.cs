using PcrMmch.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin.Users;

public class EditModel(AppDbContext db, UserManager<AppUser> users, UserAdminService service, TimeProvider time) : PageModel
{
    public AppUser AppUser { get; private set; } = null!;
    public bool LockedOut { get; private set; }
    public IReadOnlyList<AuditEvent> RecentEvents { get; private set; } = [];
    public string? TemporaryPassword { get; private set; }
    public IReadOnlyList<UserAdminService.NoticeInfo> Notices { get; private set; } = [];
    public IReadOnlyList<string> Links { get; private set; } = [];
    public string? DeleteBlocked { get; private set; }
    public HashSet<Guid> DeletedUsers { get; private set; } = [];
    [BindProperty] public string? ConfirmUserName { get; set; }

    [BindProperty] public UserInput Input { get; set; } = new();
    [BindProperty] public bool IsActive { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (!await LoadAsync(id)) return NotFound();
        Input = new UserInput
        {
            FullName = AppUser.FullName, Email = AppUser.Email,
            UnitId = AppUser.UnitId, ServiceNumber = AppUser.ServiceNumber, Phone = AppUser.PhoneNumber,
            GroupTraffic = AppUser.MmchGroups.HasFlag(MmchGroups.Traffic), GroupGeneral = AppUser.MmchGroups.HasFlag(MmchGroups.General),
            Role = (await users.GetRolesAsync(AppUser)).FirstOrDefault() ?? Roles.Pcr,
        };
        IsActive = AppUser.IsActive;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(id) ? Page() : NotFound();
        var r = await service.UpdateAsync(User, id, Input.FullName, Input.Email, Input.Role, IsActive, Input.Profile, Input.Groups);
        if (!r.Ok)
        {
            ModelState.AddModelError("", r.Error!);
            return await LoadAsync(id) ? Page() : NotFound();
        }
        TempData["Message"] = "Změny uživatele byly uloženy.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostResetPasswordAsync(Guid id)
    {
        var r = await service.ResetPasswordAsync(id);
        if (!await LoadAsync(id)) return NotFound();
        await FillInputAsync();
        if (!r.Ok) ModelState.AddModelError("", r.Error!);
        TemporaryPassword = r.TemporaryPassword; // jen v této odpovědi, bez přesměrování
        return Page();
    }

    public async Task<IActionResult> OnPostUnlockAsync(Guid id)
    {
        var r = await service.UnlockAsync(id);
        if (!r.Ok) return NotFound();
        TempData["Message"] = "Uživatel byl odblokován.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id)
    {
        var before = await db.Users.AsNoTracking().Where(x => x.Id == id).Select(x => x.UserName).FirstOrDefaultAsync();
        var r = await service.DeleteAsync(User, id, ConfirmUserName);
        if (!r.Ok)
        {
            if (!await LoadAsync(id)) return NotFound();
            await FillInputAsync();
            ModelState.AddModelError("", r.Error!);
            return Page();
        }
        if (await db.Users.AnyAsync(x => x.Id == id))
        {
            TempData["Message"] = $"Uživatel {before} měl vazby na případy nebo audit, proto byl anonymizován (smazán s vazbami).";
            return RedirectToPage(new { id });
        }
        TempData["Message"] = $"Uživatel {before} byl smazán.";
        return Redirect(Navigation.AdminUsers);
    }

    private async Task FillInputAsync()
    {
        Input = new UserInput { FullName = AppUser.FullName, Email = AppUser.Email, Role = (await users.GetRolesAsync(AppUser)).FirstOrDefault() ?? Roles.Pcr };
        IsActive = AppUser.IsActive;
    }

    private async Task<bool> LoadAsync(Guid id)
    {
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (u is null) return false;
        AppUser = u;
        LockedOut = u.LockoutEnd is { } end && end > time.GetUtcNow();
        RecentEvents = await db.AuditEvents.AsNoTracking()
            .Where(e => e.UserId == id || (e.Target == u.UserName && e.Action.StartsWith("user.")))
            .OrderByDescending(e => e.Id).Take(ListPreview.Count).ToListAsync();
        DeletedUsers = await AuditCsv.DeletedUsersAsync(db);
        var role = (await users.GetRolesAsync(u)).FirstOrDefault();
        Notices = service.NoticesFor(u, role);
        if (u.DeletedAt is null)
        {
            Links = await service.LinksAsync(id);
            DeleteBlocked = Services.CaseAccessService.UserId(User) == id ? "Vlastní účet nelze smazat."
                : role == Roles.Admin && u.IsActive && await service.ActiveAdminCountAsync() <= 1 ? "Posledního aktivního administrátora nelze smazat."
                : null;
        }
        return true;
    }
}
