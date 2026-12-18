using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 2 průvodce – nahrávání (přes AttachmentEndpoints + upload.js) a odebírání příloh.</summary>
public class VideosModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time,
    UploadService uploads, IOptions<StorageOptions> storage, IOptions<AntivirusOptions> antivirus)
    : PcrCasePageModel(db, access, audit, time)
{
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];
    public long UsedBytes { get; private set; }
    public long MaxFileBytes => uploads.MaxFileBytes;
    public long MaxCaseBytes => uploads.MaxCaseBytes;
    public string[] Extensions => storage.Value.AllowedExtensions;
    public bool AntivirusEnabled => antivirus.Value.Enabled;
    /// <summary>Některý soubor čeká na antivir – stránka se sama obnovuje (scan-refresh.js).</summary>
    public bool ScanPending => Attachments.Any(a => a.Status == AttachmentStatus.Complete && a.ScanStatus == ScanStatus.Pending);

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        Attachments = Case.Attachments.OrderBy(a => a.CreatedAt).ToList();
        UsedBytes = Attachments.Where(a => a.Status != AttachmentStatus.Failed)
            .Sum(a => a.Status == AttachmentStatus.Complete ? a.SizeBytes : a.DeclaredSize);
        return Page();
    }

    /// <summary>Volitelné údaje o záznamu (čas pořízení, místo/zdroj, poznámka, ruční délka).</summary>
    public async Task<IActionResult> OnPostDetailsAsync(Guid id, Guid attachmentId, string? recordedAt, string? source, string? note, string? duration)
    {
        if (await LoadAsync(id, requireEditable: true) is { } stop) return stop;
        var when = AppTime.ParseLocalInput(recordedAt);
        var length = AppTime.ParseDuration(duration);
        if ((!string.IsNullOrWhiteSpace(recordedAt) && when is null) || (!string.IsNullOrWhiteSpace(duration) && length is null))
        {
            TempData["Message"] = "Údaje o záznamu nebyly uloženy: neplatné datum nebo délka (zadejte např. 4:05 nebo 1:02:03).";
            return RedirectToPage(new { id });
        }
        var r = await uploads.UpdateDetailsAsync(User, id, attachmentId, when, source, note, length);
        TempData["Message"] = r.Message;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid id, Guid attachmentId)
    {
        if (await LoadAsync(id, requireEditable: true) is { } stop) return stop;
        var r = await uploads.RemoveAsync(User, id, attachmentId);
        TempData["Message"] = r.Message;
        return RedirectToPage(new { id });
    }
}
