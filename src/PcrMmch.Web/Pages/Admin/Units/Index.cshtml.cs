using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin.Units;

/// <summary>Číselník útvarů PČR (0.12.1): založení, přejmenování, (de)aktivace. Útvar se nemaže.</summary>
public class IndexModel(PcrUnitService units, AppDbContext db, IOptions<AccessOptions> access) : PageModel
{
    public IReadOnlyList<PcrUnitRow> Units { get; private set; } = [];
    /// <summary>Aktivní uživatelé PČR bez útvaru – v režimu Unit vidí jen vlastní případy.</summary>
    public int PcrWithoutUnit { get; private set; }
    public bool UnitMode => access.Value.PcrVisibilityIsUnit;
    public string Visibility => access.Value.PcrVisibility;
    [BindProperty] public string? Name { get; set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync() => await LoadAsync();

    private async Task LoadAsync()
    {
        Units = await units.ListAsync();
        PcrWithoutUnit = await PcrWithoutUnitAsync(db);
    }

    public static Task<int> PcrWithoutUnitAsync(AppDbContext db) =>
        (from u in db.Users
         where u.DeletedAt == null && u.IsActive && u.UnitId == null
         join ur in db.UserRoles on u.Id equals ur.UserId
         join r in db.Roles on ur.RoleId equals r.Id
         where r.Name == Roles.Pcr
         select u.Id).CountAsync();

    private async Task<IActionResult> ResultAsync(UserAdminResult res, string ok)
    {
        if (res.Ok)
        {
            TempData["Message"] = ok;
            return RedirectToPage();
        }
        Error = res.Error;
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync() =>
        await ResultAsync(await units.CreateAsync(Name), $"Útvar „{PcrUnitService.Normalize(Name)}“ byl založen.");

    public async Task<IActionResult> OnPostRenameAsync(Guid id) =>
        await ResultAsync(await units.RenameAsync(id, Name), "Útvar byl přejmenován.");

    public async Task<IActionResult> OnPostActiveAsync(Guid id, bool active) =>
        await ResultAsync(await units.SetActiveAsync(id, active), active ? "Útvar byl aktivován." : "Útvar byl deaktivován.");
}
