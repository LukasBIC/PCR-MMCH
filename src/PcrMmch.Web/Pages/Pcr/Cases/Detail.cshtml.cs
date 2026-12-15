using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>
/// Odeslaný případ pro PČR – jen ke čtení (Access:PcrCanViewAfterSubmit). Videa ani interní evidence MMCH se nezobrazují.
/// </summary>
public class DetailModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time, SubmissionService submission)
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

    /// <summary>Stažení PDF protokolu (jen přes kontrolovaný endpoint s auditem, po ověření SHA-256).</summary>
    public async Task<IActionResult> OnGetProtocolAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: false) is { } stop) return stop;
        var h = await Db.Handovers.AsNoTracking().FirstOrDefaultAsync(x => x.CaseId == id);
        if (h is null || Case.PurgedAt is not null)
            return NotFound();
        var path = await submission.VerifiedProtocolPathAsync(h);
        if (path is null)
            return StatusCode(StatusCodes.Status500InternalServerError);
        await Audit.WriteAsync(AuditService.Actions.ProtocolDownloaded, caseId: id, target: h.Number);
        return PhysicalFile(path, "application/pdf", $"Predavaci-protokol-{h.Number}.pdf");
    }

    /// <summary>Stažení potvrzení o převzetí MMCH (bez osobních údajů přestupce; ověření SHA-256, audit).</summary>
    public async Task<IActionResult> OnGetReceiptAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: false) is { } stop) return stop;
        var h = await Db.Handovers.AsNoTracking().FirstOrDefaultAsync(x => x.CaseId == id);
        if (h?.ReceiptStorageKey is null || Case.PurgedAt is not null)
            return NotFound();
        var path = await submission.VerifiedReceiptPathAsync(h);
        if (path is null)
            return StatusCode(StatusCodes.Status500InternalServerError);
        await Audit.WriteAsync(AuditService.Actions.ReceiptDownloaded, caseId: id, target: h.Number);
        return PhysicalFile(path, "application/pdf", $"Potvrzeni-o-prevzeti-{h.Number}.pdf");
    }
}
