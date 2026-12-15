using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages;

/// <summary>
/// Krátký odkaz z QR kódu v PDF (/p/PRE-2026-000001): vyžaduje přihlášení (nepřihlášeného pošle na přihlášení a zpět),
/// číslo předání převede na případ a přesměruje na detail podle role. Oprávnění se ověří stejně jako na detailu;
/// neexistující i nepřístupné předání odpoví stejně – 404.
/// </summary>
public class PredaniModel(AppDbContext db, CaseAccessService access) : PageModel
{
    public async Task<IActionResult> OnGetAsync(string number, CancellationToken ct)
    {
        var normalized = (number ?? "").Trim().ToUpperInvariant();
        if (normalized.Length is 0 or > 40) return NotFound();
        var caseId = await db.Handovers.AsNoTracking().Where(h => h.Number == normalized).Select(h => (Guid?)h.CaseId).FirstOrDefaultAsync(ct);
        if (caseId is not { } id) return NotFound();
        if (User.IsInRole(Roles.Mmch) && await access.FindForMmchAsync(User, id, ct: ct) is not null)
            return LocalRedirect($"/Mmch/Cases/{id}");
        if (User.IsInRole(Roles.Pcr) && await access.FindForPcrAsync(User, id, ct: ct) is not null)
            return LocalRedirect($"/Pcr/Cases/{id}");
        return NotFound();
    }
}
