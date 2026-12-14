using Microsoft.AspNetCore.Mvc;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 3 průvodce – rekapitulace, kontrola připravenosti a odeslání na MMCH.</summary>
public class ReviewModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time, SubmissionService submission)
    : PcrCasePageModel(db, access, audit, time)
{
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];
    public IReadOnlyList<string> Problems { get; private set; } = [];
    public string SubmitterName { get; private set; } = "";

    [BindProperty] public bool Confirm { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        Fill();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        if (!Confirm)
        {
            Fill();
            ModelState.AddModelError(nameof(Confirm), "Před odesláním potvrďte správnost údajů a souhlas s uzamčením.");
            return Page();
        }

        var r = await submission.SubmitAsync(User, id);
        switch (r.Status)
        {
            case SubmitStatus.Submitted:
                TempData["Message"] = $"Případ byl odeslán. Číslo předání {r.HandoverNumber}.";
                return RedirectToPage("/Pcr/Cases/Detail", new { id });
            case SubmitStatus.AlreadySubmitted:
                TempData["Message"] = "Případ už byl odeslán (opakovaný požadavek se nezpracoval).";
                return RedirectToPage("/Pcr/Cases/Detail", new { id });
            case SubmitStatus.NotFound:
                return NotFound();
            default:
                Fill();
                Problems = r.Problems ?? [];
                return Page();
        }
    }

    private void Fill()
    {
        Attachments = Case.Attachments.Where(a => a.Status != AttachmentStatus.Failed).OrderBy(a => a.CreatedAt).ToList();
        Problems = CaseRules.SubmissionProblems(Case, AppTime.CurrentYear(Time));
        SubmitterName = User.FindFirst(AppClaims.FullName)?.Value ?? User.Identity?.Name ?? "";
    }
}
