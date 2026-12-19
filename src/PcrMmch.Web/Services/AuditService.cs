using System.Security.Claims;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>
/// Zápis auditních událostí. Do detailu nikdy nepatří hesla, tokeny ani údaje o přestupci.
/// Tabulka je v databázi chráněna triggerem proti UPDATE/DELETE.
/// </summary>
public class AuditService(AppDbContext db, IHttpContextAccessor http, TimeProvider time,
    Infrastructure.AuditThrottle throttle, Microsoft.Extensions.Options.IOptions<Infrastructure.SecurityOptions> security)
{
    public static class Actions
    {
        public const string LoginSuccess = "login.success";
        public const string LoginFailed = "login.failed";
        public const string LoginRateLimited = "login.rate_limited";
        public const string Logout = "logout";
        public const string SessionExpired = "session.expired";
        public const string PasswordChanged = "user.password_changed";
        public const string UserCreated = "user.created";
        public const string UserUpdated = "user.updated";
        public const string UserRoleChanged = "user.role_changed";
        public const string UserDeleted = "user.deleted";
        public const string UserAnonymized = "user.anonymized";
        /// <summary>Změna roku skartace (do 0.9.x) – jen pro zobrazení starých událostí.</summary>
        public const string ShredYearChanged = "case.shred_year_changed";
        public const string ShredDateChanged = "case.shred_date_changed";
        public const string OffenseKindChanged = "case.offense_kind_changed";
        public const string UserGroupsChanged = "user.groups_changed";
        public const string UserUnitChanged = "user.unit_changed";
        public const string UnitCreated = "unit.created";
        public const string UnitRenamed = "unit.renamed";
        public const string UnitActivated = "unit.activated";
        public const string UnitDeactivated = "unit.deactivated";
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
        public const string AttachmentDetailsUpdated = "attachment.details_updated";
        public const string AttachmentScanClean = "attachment.scan_clean";
        public const string AttachmentScanError = "attachment.scan_error";
        public const string AttachmentInfected = "attachment.infected";
        public const string AttachmentRescanRequested = "attachment.rescan_requested";
        /// <summary>Vytvoření potvrzení o převzetí (do 0.9.x) – jen pro zobrazení starých událostí.</summary>
        public const string ReceiptCreated = "receipt.created";
        public const string ReceiptDownloaded = "receipt.downloaded";
        public const string CaseReceived = "case.received";
        public const string MmchInfoUpdated = "case.mmch_info_updated";
        public const string AccessDenied = "access.denied";
        public const string AccessDeniedThrottled = "access.denied_throttled";
        public const string RetentionHoldChanged = "retention.hold_changed";
        public const string RetentionPurged = "retention.purged";
        public const string TestCasePurged = "case.test_purged";
        public const string NumberingReset = "handover.numbering_reset";
        public const string OutboxRetried = "outbox.retried";
        // Podatelna (0.13.0): nastavení, zařazení protokolu, výsledek doručení, testovací e-mail.
        public const string FilingSettingsChanged = "filing.settings_changed";
        public const string FilingQueued = "filing.queued";
        public const string FilingSent = "filing.sent";
        public const string FilingAttemptFailed = "filing.attempt_failed";
        public const string FilingFailed = "filing.failed";
        public const string FilingTestQueued = "filing.test_queued";
        public const string AuditExported = "audit.exported";
        public const string AuditPrinted = "audit.printed";
    }

    /// <summary>
    /// Přidá událost do kontextu; uloží se spolu s ostatními změnami (stejná transakce).
    /// Odepřené přístupy se zapisují nejvýše Security:AccessDeniedAuditPerMinute za uživatele (či adresu) a minutu;
    /// při překročení se jednou zapíše access.denied_throttled a další odepření v té minutě se nezapisují (vrací null).
    /// </summary>
    public AuditEvent? Add(string action, Guid? caseId = null, string? target = null, string? detail = null, bool success = true,
        Guid? userId = null, string? userName = null)
    {
        var ctx = http.HttpContext;
        var principal = ctx?.User;
        Guid? uid = userId;
        if (uid is null && Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed))
            uid = parsed;

        if (action == Actions.AccessDenied)
        {
            var key = "denied:" + (uid?.ToString() ?? ctx?.Connection.RemoteIpAddress?.ToString() ?? "system");
            switch (throttle.Check(key, security.Value.AccessDeniedAuditPerMinute, TimeSpan.FromMinutes(1)))
            {
                case Infrastructure.ThrottleDecision.Suppressed:
                    return null;
                case Infrastructure.ThrottleDecision.FirstSuppressed:
                    action = Actions.AccessDeniedThrottled;
                    caseId = null;
                    target = null;
                    detail = $"více než {security.Value.AccessDeniedAuditPerMinute} odepřených přístupů za minutu; další v této minutě se nezapisují";
                    break;
            }
        }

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
