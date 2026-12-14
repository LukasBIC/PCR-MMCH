using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>
/// Odeslaný případ pro PČR – jen ke čtení (Access:PcrCanViewAfterSubmit). Videa ani interní evidence MMCH se nezobrazují.
/// </summary>
public class DetailModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time)
    : PcrCasePageModel(db, access, audit, time)
{
    public Handover? Handover { get; private set; }
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];
    public string CreatedByName { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: false, includeAttachments: true) is { } stop) return stop;
        if (CaseAccessService.PcrCanEdit(Case))
            return RedirectToPage("/Pcr/Cases/Review", new { id });

        Handover = await Db.Handovers.AsNoTracking().FirstOrDefaultAsync(h => h.CaseId == id);
        Attachments = Case.Attachments.Where(a => a.Status == AttachmentStatus.Complete).OrderBy(a => a.CreatedAt).ToList();
        CreatedByName = await Db.Users.Where(u => u.Id == Case.CreatedById).Select(u => u.FullName).FirstOrDefaultAsync() ?? "";
        await Audit.WriteAsync(AuditService.Actions.CaseViewed, caseId: id, target: Handover?.Number ?? Case.CaseNumber);
        return Page();
    }
}
