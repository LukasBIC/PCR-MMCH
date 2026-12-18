using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 1 průvodce – založení nového rozpracovaného případu.</summary>
public class NewModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time)
    : PcrCasePageModel(db, access, audit, time)
{
    [BindProperty] public CaseInput Input { get; set; } = new();

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Input.OffenderBirthDate is { } bd && CaseRules.ValidateBirthDate(bd, Infrastructure.AppTime.Today(Time)) is { } err)
            ModelState.AddModelError("Input.OffenderBirthDate", err);
        if (!ModelState.IsValid)
            return Page();

        var now = Time.GetUtcNow();
        var c = new Case
        {
            Id = Guid.NewGuid(),
            Status = CaseStatus.Draft,
            CreatedById = CurrentUserId,
            // Případ patří útvaru autora v okamžiku založení (viditelnost v režimu Unit).
            PcrUnitId = await Db.Users.Where(u => u.Id == CurrentUserId).Select(u => u.UnitId).FirstOrDefaultAsync(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        Input.ApplyTo(c);
        Db.Cases.Add(c);
        // Audit ve stejné transakci jako založení. Do auditu jde jen ČJ, ne údaje o přestupci.
        Audit.Add(AuditService.Actions.CaseCreated, caseId: c.Id, target: c.CaseNumber);
        await Db.SaveChangesAsync();
        return RedirectToPage("/Pcr/Cases/Videos", new { id = c.Id });
    }
}
