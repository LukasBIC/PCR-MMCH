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

    [BindProperty] public UserInput Input { get; set; } = new();
    [BindProperty] public bool IsActive { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (!await LoadAsync(id)) return NotFound();
        Input = new UserInput
        {
            FullName = AppUser.FullName, Email = AppUser.Email,
            Unit = AppUser.Unit, ServiceNumber = AppUser.ServiceNumber, Phone = AppUser.PhoneNumber,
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
        return true;
    }
}
