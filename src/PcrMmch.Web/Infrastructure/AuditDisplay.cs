using A = PcrMmch.Web.Services.AuditService.Actions;

namespace PcrMmch.Web.Infrastructure;

/// <summary>České popisky auditních akcí pro administraci.</summary>
public static class AuditDisplay
{
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [A.LoginSuccess] = "Přihlášení",
        [A.LoginFailed] = "Neúspěšné přihlášení",
        [A.LoginRateLimited] = "Překročen limit pokusů o přihlášení",
        [A.SessionExpired] = "Vypršení relace (absolutní limit)",
        [A.UserRoleChanged] = "Změna role uživatele",
        [A.Logout] = "Odhlášení",
        [A.PasswordChanged] = "Změna hesla",
        [A.UserCreated] = "Založení uživatele",
        [A.UserUpdated] = "Úprava uživatele",
        [A.PasswordReset] = "Reset hesla",
        [A.UserUnlocked] = "Odblokování uživatele",
        [A.AdminBootstrapped] = "Založení administrátora (CLI)",
        [A.CaseCreated] = "Založení případu",
        [A.CaseUpdated] = "Úprava případu",
        [A.CaseDeleted] = "Smazání rozpracovaného případu",
        [A.AttachmentUploaded] = "Nahrání videa",
        [A.AttachmentRemoved] = "Odebrání videa",
        [A.AttachmentUploadFailed] = "Nahrávání selhalo",
        [A.AttachmentCleanup] = "Úklid nedokončeného nahrávání",
        [A.CaseSubmitted] = "Odeslání případu",
        [A.CaseViewed] = "Zobrazení případu",
        [A.AttachmentPlayed] = "Přehrání videa",
        [A.AttachmentDownloaded] = "Stažení videa",
        [A.ProtocolDownloaded] = "Stažení protokolu",
        [A.CaseReceived] = "Převzetí případu",
        [A.MmchInfoUpdated] = "Změna interní evidence",
        [A.AccessDenied] = "Odepřený přístup",
        [A.AccessDeniedThrottled] = "Odepřené přístupy – další nezapisovány",
        [A.RetentionHoldChanged] = "Pozastavení skartace",
        [A.RetentionPurged] = "Skartace (výmaz)",
        [A.OutboxRetried] = "Opakování avíza",
    };

    public static string Label(string action) => Labels.TryGetValue(action, out var l) ? l : action;
}
