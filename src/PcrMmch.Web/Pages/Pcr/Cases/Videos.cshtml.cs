using Microsoft.AspNetCore.Mvc;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 2 průvodce – přílohy. Samotný streamovaný upload přibude v kroku 5 (CLAUDE.md bod 7.5).</summary>
public class VideosModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time)
    : PcrCasePageModel(db, access, audit, time)
{
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        Attachments = Case.Attachments.OrderBy(a => a.CreatedAt).ToList();
        return Page();
    }
}
