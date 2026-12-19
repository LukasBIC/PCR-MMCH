using PcrMmch.Web.Domain;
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
        [A.ShredDateChanged] = "Změna data skartace (MMCH)",
        [A.OffenseKindChanged] = "Zařazení / oprava druhu přestupku (MMCH)",
        [A.UserGroupsChanged] = "Změna skupin uživatele MMCH",
        [A.UserUnitChanged] = "Změna útvaru uživatele PČR",
        [A.FilingSettingsChanged] = "Změna nastavení podatelny",
        [A.FilingQueued] = "Protokol zařazen k odeslání do podatelny",
        [A.FilingSent] = "Protokol odeslán do podatelny",
        [A.FilingAttemptFailed] = "Odeslání do podatelny selhalo (bude zopakováno)",
        [A.FilingFailed] = "Odeslání do podatelny definitivně selhalo",
        [A.FilingTestQueued] = "Testovací e-mail do podatelny",
        [A.UnitCreated] = "Založení útvaru PČR",
        [A.UnitRenamed] = "Přejmenování útvaru PČR",
        [A.UnitActivated] = "Aktivace útvaru PČR",
        [A.UnitDeactivated] = "Deaktivace útvaru PČR",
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
        [A.AttachmentUploaded] = "Nahrání souboru",
        [A.AttachmentRemoved] = "Odebrání souboru",
        [A.AttachmentUploadFailed] = "Nahrávání selhalo",
        [A.AttachmentCleanup] = "Úklid nedokončeného nahrávání",
        [A.CaseSubmitted] = "Odeslání případu",
        [A.CaseViewed] = "Zobrazení případu",
        [A.AttachmentPlayed] = "Přehrání videa",
        [A.AttachmentDownloaded] = "Stažení souboru",
        [A.ProtocolDownloaded] = "Stažení protokolu",
        [A.AttachmentDetailsUpdated] = "Údaje o záznamu",
        [A.AttachmentScanClean] = "Antivir: bez nálezu",
        [A.AttachmentScanError] = "Antivir: chyba kontroly",
        [A.AttachmentInfected] = "Antivir: nález, karanténa",
        [A.AttachmentRescanRequested] = "Antivir: nová kontrola",
        [A.ReceiptCreated] = "Vytvoření potvrzení o převzetí",
        [A.ReceiptDownloaded] = "Stažení potvrzení o převzetí",
        [A.CaseReceived] = "Převzetí případu",
        [A.MmchInfoUpdated] = "Změna interní evidence",
        [A.AccessDenied] = "Odepřený přístup",
        [A.AccessDeniedThrottled] = "Odepřené přístupy – další nezapisovány",
        [A.RetentionHoldChanged] = "Pozastavení skartace",
        [A.RetentionPurged] = "Skartace provedena",
        [A.TestCasePurged] = "Odstranění testovacího případu",
        [A.UserDeleted] = "Uživatel smazán",
        [A.UserAnonymized] = "Uživatel anonymizován (smazán s vazbami)",
        [A.NumberingReset] = "Číslování předání vráceno na začátek",
        [A.OutboxRetried] = "Opakování avíza",
        [A.AuditExported] = "Export auditu (CSV)",
        [A.AuditPrinted] = "Tisk auditu",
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
    /// <summary>
    /// Objekt události. U přihlášení a odhlášení je jím obvykle sám uživatel – pak se neopakuje.
    /// (Neúspěšné přihlášení na cizí nebo neexistující účet objekt ukazuje dál.)
    /// </summary>
    public static string? Target(string action, string? target, string? userName) =>
        action is PcrMmch.Web.Services.AuditService.Actions.LoginSuccess or PcrMmch.Web.Services.AuditService.Actions.LoginFailed
            or PcrMmch.Web.Services.AuditService.Actions.LoginRateLimited or PcrMmch.Web.Services.AuditService.Actions.Logout
        && string.Equals(target, userName, StringComparison.OrdinalIgnoreCase)
            ? null
            : target;

    /// <summary>IPv4 adresa zapsaná jako IPv6 (::ffff:10.0.0.1) se zobrazí jako 10.0.0.1. V auditu se nic nemění.</summary>
    public static string? Ip(string? ip) =>
        ip is not null && ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) && ip.Contains('.') ? ip[7..] : ip;

    public static string Actor(string userName) => userName == "cli" ? "příkaz na serveru" : userName;

    /// <summary>
    /// Uživatel auditního záznamu: u anonymizovaného účtu „Smazaný uživatel (původně &lt;login&gt;)“ – původní login
    /// je jen v auditu (záznam si ho drží od okamžiku události).
    /// </summary>
    public static string User(AuditEvent e, IReadOnlySet<Guid>? deletedUsers) =>
        e.UserId is { } id && deletedUsers?.Contains(id) == true
            ? $"{Services.Admin.UserAdminService.DeletedName} (původně {e.UserName})"
            : Actor(e.UserName);
}
