using System.Security.Claims;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>
/// Zápis auditních událostí. Do detailu nikdy nepatří hesla, tokeny ani údaje o přestupci.
/// Tabulka je v databázi chráněna triggerem proti UPDATE/DELETE.
/// </summary>
public class AuditService(AppDbContext db, IHttpContextAccessor http, TimeProvider time)
{
    public static class Actions
    {
        public const string LoginSuccess = "login.success";
        public const string LoginFailed = "login.failed";
        public const string Logout = "logout";
        public const string PasswordChanged = "user.password_changed";
        public const string UserCreated = "user.created";
        public const string UserUpdated = "user.updated";
        public const string PasswordReset = "user.password_reset";
        public const string UserUnlocked = "user.unlocked";
        public const string AdminBootstrapped = "admin.bootstrapped";
        public const string CaseCreated = "case.created";
        public const string CaseUpdated = "case.updated";
        public const string CaseDeleted = "case.deleted";
        public const string AttachmentUploaded = "attachment.uploaded";
        public const string AttachmentRemoved = "attachment.removed";
        public const string AttachmentUploadFailed = "attachment.upload_failed";
        public const string AttachmentCleanup = "attachment.cleanup";
        public const string CaseSubmitted = "case.submitted";
        public const string CaseViewed = "case.viewed";
        public const string AttachmentDownloaded = "attachment.downloaded";
        public const string AttachmentPlayed = "attachment.played";
        public const string ProtocolDownloaded = "protocol.downloaded";
        public const string CaseReceived = "case.received";
        public const string MmchInfoUpdated = "case.mmch_info_updated";
        public const string AccessDenied = "access.denied";
        public const string RetentionHoldChanged = "retention.hold_changed";
        public const string RetentionPurged = "retention.purged";
        public const string OutboxRetried = "outbox.retried";
    }

    /// <summary>Přidá událost do kontextu; uloží se spolu s ostatními změnami (stejná transakce).</summary>
    public AuditEvent Add(string action, Guid? caseId = null, string? target = null, string? detail = null, bool success = true,
        Guid? userId = null, string? userName = null)
    {
        var ctx = http.HttpContext;
        var principal = ctx?.User;
        Guid? uid = userId;
        if (uid is null && Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed))
            uid = parsed;

        var ev = new AuditEvent
        {
            At = time.GetUtcNow(),
            UserId = uid,
            UserName = userName ?? principal?.Identity?.Name ?? "system",
            Action = action,
            CaseId = caseId,
            Target = target,
            Detail = detail,
            Success = success,
            IpAddress = ctx?.Connection.RemoteIpAddress?.ToString(),
        };
        db.AuditEvents.Add(ev);
        return ev;
    }

    public async Task WriteAsync(string action, Guid? caseId = null, string? target = null, string? detail = null, bool success = true,
        Guid? userId = null, string? userName = null, CancellationToken ct = default)
    {
        Add(action, caseId, target, detail, success, userId, userName);
        await db.SaveChangesAsync(ct);
    }
}
