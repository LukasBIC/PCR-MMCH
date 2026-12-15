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
        [A.ShredYearChanged] = "Změna roku skartace (MMCH)",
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

    /// <summary>
    /// Srozumitelný popis změny účtu pro přehled administrátora (auditní log ukazuje detail beze změny):
    /// „role=Mmch; zdroj=cli“ → „Uživatel MMCH · příkazová řádka na serveru“, „Mmch→Pcr“ → „Uživatel MMCH → Uživatel PČR“.
    /// </summary>
    public static string AccountChangeDetail(string action, string? detail, BrandingOptions b)
    {
        string Role(string r) => PcrMmch.Web.Pages.Admin.Users.IndexModel.RoleLabel(
            PcrMmch.Web.Domain.Roles.All.FirstOrDefault(x => string.Equals(x, r.Trim(), StringComparison.OrdinalIgnoreCase)) ?? r.Trim(), b);
        if (action == A.PasswordReset) return "nové dočasné heslo, změna při přihlášení";
        if (string.IsNullOrWhiteSpace(detail)) return "";
        if (action == A.UserRoleChanged && detail.Split('→') is [var from, var to])
            return $"{(from.Trim() == "žádná" ? "bez role" : Role(from))} → {Role(to)}";
        var parts = detail.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2) switch
            {
                ["role", var r] => Role(r),
                ["zdroj", "cli"] => "příkazová řádka na serveru",
                ["zdroj", "web"] => "administrace",
                _ => p,
            });
        return string.Join(" · ", parts);
    }

    /// <summary>Kdo změnu provedl: „cli“ (příkaz na serveru) srozumitelně, jinak přihlašovací jméno.</summary>
    public static string Actor(string userName) => userName == "cli" ? "příkaz na serveru" : userName;
}
