using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Infrastructure;

/// <summary>
/// Kontrolovaný přístup MMCH k přílohám (přehrání videa i stažení originálu, archiv ZIP jen ke stažení). Soubory nejsou
/// dostupné přes statické adresy; každé stažení a každé zahájení přehrávání se audituje. Od 0.12.0 jen soubory, které
/// prošly antivirovou kontrolou (<see cref="Attachment.Released"/>).
/// </summary>
public static class MmchFileEndpoints
{
    public static string VideoUrl(Guid caseId, Guid attachmentId, bool download = false) =>
        $"/Mmch/Cases/{caseId}/Videos/{attachmentId}" + (download ? "?download=1" : "");

    /// <summary>Typy, které běžné prohlížeče umí přehrát; ostatní (AVI, MKV, DAV) jen ke stažení.</summary>
    public static bool IsPlayable(Attachment a) => a.ContentType is "video/mp4" or "video/quicktime" && a.Released;

    public static IEndpointRouteBuilder MapMmchFileEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/Mmch/Cases/{id:guid}/Videos/{attachmentId:guid}", async (Guid id, Guid attachmentId, HttpContext ctx,
            CaseAccessService access, AppDbContext db, AuditService audit, UploadService uploads, ILoggerFactory logs) =>
        {
            var c = await access.VisibleToMmch(ctx.User).AsNoTracking().Include(x => x.Handover)
                .FirstOrDefaultAsync(x => x.Id == id, ctx.RequestAborted);
            var a = c is not null && CaseAccessService.MmchCanAccessFiles(c)
                ? await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.CaseId == id
                                                                            && x.Status == AttachmentStatus.Complete, ctx.RequestAborted)
                : null;
            if (a is null)
            {
                await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: id, target: $"attachment:{attachmentId}", success: false);
                return Results.NotFound();
            }

            if (!a.Released)
            {
                await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: id, target: $"attachment:{a.Id}",
                    detail: $"antivir={a.ScanStatus}", success: false);
                return Results.Problem(a.ScanStatus == ScanStatus.Pending
                    ? "Soubor se ještě kontroluje antivirem." : "Soubor neprošel antivirovou kontrolou a není přístupný.", statusCode: 409);
            }

            var path = uploads.FinalPath(a);
            if (!File.Exists(path))
            {
                logs.CreateLogger("MmchFiles").LogError("Soubor přílohy {AttachmentId} chybí v úložišti", a.Id);
                return Results.Problem("Soubor není v úložišti k dispozici.", statusCode: 500);
            }

            // Archiv ZIP ani záznam Dahua DAV se nikdy nezobrazují v prohlížeči – vždy jen stažení jako příloha.
            var download = ctx.Request.Query["download"] == "1" || a.IsArchive || a.IsDav;
            // Přehrávač stahuje video po částech (Range); audituje se jen začátek přehrávání, ne každý požadavek.
            var range = ctx.Request.Headers.Range.ToString();
            if (download || range.Length == 0 || range.StartsWith("bytes=0-", StringComparison.Ordinal))
                await audit.WriteAsync(download ? AuditService.Actions.AttachmentDownloaded : AuditService.Actions.AttachmentPlayed,
                    caseId: id, target: $"attachment:{a.Id}", detail: $"handover={c!.Handover?.Number}; size={a.SizeBytes}");

            var type = string.IsNullOrEmpty(a.ContentType) ? "application/octet-stream" : a.ContentType;
            return download
                ? Results.File(path, a.IsArchive ? "application/zip" : "application/octet-stream", a.OriginalFileName, enableRangeProcessing: true)
                : Results.File(path, type, enableRangeProcessing: true);
        })
        .RequireAuthorization(Roles.Mmch);
        return app;
    }
}
