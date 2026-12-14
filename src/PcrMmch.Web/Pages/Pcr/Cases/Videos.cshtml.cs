using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 2 průvodce – nahrávání (přes AttachmentEndpoints + upload.js) a odebírání příloh.</summary>
public class VideosModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time,
    UploadService uploads, IOptions<StorageOptions> storage)
    : PcrCasePageModel(db, access, audit, time)
{
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];
    public long UsedBytes { get; private set; }
    public long MaxFileBytes => uploads.MaxFileBytes;
    public long MaxCaseBytes => uploads.MaxCaseBytes;
    public string[] Extensions => storage.Value.AllowedExtensions;

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        Attachments = Case.Attachments.OrderBy(a => a.CreatedAt).ToList();
        UsedBytes = Attachments.Where(a => a.Status != AttachmentStatus.Failed)
            .Sum(a => a.Status == AttachmentStatus.Complete ? a.SizeBytes : a.DeclaredSize);
        return Page();
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid id, Guid attachmentId)
    {
        if (await LoadAsync(id, requireEditable: true) is { } stop) return stop;
        var r = await uploads.RemoveAsync(User, id, attachmentId);
        TempData["Message"] = r.Message;
        return RedirectToPage(new { id });
    }
}
