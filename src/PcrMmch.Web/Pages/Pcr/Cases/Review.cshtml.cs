using Microsoft.AspNetCore.Mvc;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 3 průvodce – rekapitulace a kontrola připravenosti. Odeslání přibude v kroku 6 (CLAUDE.md bod 7.6).</summary>
public class ReviewModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time)
    : PcrCasePageModel(db, access, audit, time)
{
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];
    public IReadOnlyList<string> Problems { get; private set; } = [];
    public string SubmitterName { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        Attachments = Case.Attachments.Where(a => a.Status != AttachmentStatus.Failed).OrderBy(a => a.CreatedAt).ToList();
        Problems = CaseRules.SubmissionProblems(Case, AppTime.CurrentYear(Time));
        SubmitterName = User.FindFirst(AppClaims.FullName)?.Value ?? User.Identity?.Name ?? "";
        return Page();
    }
}
