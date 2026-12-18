using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services.Admin;

/// <summary>
/// Profil předávajícího (útvar z číselníku, služební číslo, telefon) – uvádí se v předávacím protokolu.
/// Útvar zároveň určuje viditelnost případů PČR v režimu Access:PcrVisibility=Unit.
/// </summary>
public record UserProfile(Guid? UnitId, string? ServiceNumber, string? Phone)
{
    public UserProfile Normalized() => new(UnitId == Guid.Empty ? null : UnitId, Clean(ServiceNumber), Clean(Phone));
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public record UserAdminResult(bool Ok, string? Error = null, string? TemporaryPassword = null, Guid? UserId = null)
{
    public static UserAdminResult Fail(string error) => new(false, error);
}

/// <summary>
/// Správa uživatelů administrátorem. Dočasná hesla jsou náhodná, zobrazí se jednou a uživatel je musí změnit.
/// Pojistky: administrátor nemůže deaktivovat sám sebe ani si odebrat roli Admin a vždy musí zůstat
/// aspoň jeden aktivní administrátor. Změna role nebo deaktivace odhlásí uživatele (security stamp, do 1 minuty).
/// </summary>
public class UserAdminService(AppDbContext db, UserManager<AppUser> users, AuditService audit, TimeProvider time,
    Mail.OutboxService outbox, Mail.OutboxSignal signal, IHttpContextAccessor http)
{
    private string Actor => http.HttpContext?.User.Identity?.Name ?? "neznámý";

    public const int FullNameMax = 200;
    public const int UnitMax = 200;
    public const int ServiceNumberMax = 50;
    public const int PhoneMax = 50;

    public async Task<UserAdminResult> CreateAsync(string userName, string fullName, string? email, string role,
        UserProfile? profile = null, MmchGroups groups = MmchGroups.None)
    {
        profile = (profile ?? new(null, null, null)).Normalized();
        if (!Roles.All.Contains(role)) return UserAdminResult.Fail("Neplatná role.");
        PcrUnit? unit = null;
        if (profile.UnitId is { } unitId && (unit = await db.PcrUnits.FirstOrDefaultAsync(u => u.Id == unitId && u.IsActive)) is null)
            return UserAdminResult.Fail("Zvolený útvar neexistuje nebo je neaktivní.");
        userName = userName.Trim();
        if (userName.StartsWith(DeletedPrefix, StringComparison.OrdinalIgnoreCase))
            return UserAdminResult.Fail($"Přihlašovací jméno nesmí začínat „{DeletedPrefix}“ (vyhrazeno pro smazané účty).");
        if (await users.FindByNameAsync(userName) is not null)
            return UserAdminResult.Fail("Uživatel s tímto přihlašovacím jménem už existuje.");

        var password = CliCommands.GeneratePasswordFor(userName, fullName);
        var user = new AppUser
        {
            UserName = userName,
            FullName = fullName.Trim(),
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            IsActive = true,
            MustChangePassword = true,
            CreatedAt = time.GetUtcNow(),
            LockoutEnabled = true,
            UnitId = unit?.Id,
            Unit = unit?.Name,
            ServiceNumber = profile.ServiceNumber,
            PhoneNumber = profile.Phone,
            MmchGroups = groups & (MmchGroups.Traffic | MmchGroups.General),
        };
        var res = await users.CreateAsync(user, password);
        if (!res.Succeeded)
            return UserAdminResult.Fail(string.Join(" ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        var groupText = role == Roles.Mmch ? $"; skupiny {Infrastructure.CaseDisplay.GroupsLabel(user.MmchGroups)}"
            : unit is not null ? $"; útvar {unit.Name}" : "";
        outbox.EnqueueSecurityNotice("založení účtu", userName, $"role {role}{groupText}", Actor, "web");
        await audit.WriteAsync(AuditService.Actions.UserCreated, target: userName, detail: $"role={role}{groupText}; zdroj=web");
        signal.Notify();
        return new(true, TemporaryPassword: password, UserId: user.Id);
    }

    /// <summary>
    /// Úprava uživatele. <paramref name="profile"/> null = profil předávajícího beze změny, <paramref name="groups"/> null = skupiny MMCH beze změny. Změna skupin je bezpečnostně
    /// významná: audit, bezpečnostní avízo a odhlášení uživatele (security stamp, do 1 minuty). Přístup k případům
    /// se tím mění okamžitě – skupiny se čtou z databáze při každém dotazu.
    /// </summary>
    public async Task<UserAdminResult> UpdateAsync(ClaimsPrincipal actor, Guid id, string fullName, string? email, string role, bool isActive,
        UserProfile? profile = null, MmchGroups? groups = null)
    {
        if (!Roles.All.Contains(role)) return UserAdminResult.Fail("Neplatná role.");
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return UserAdminResult.Fail("Uživatel neexistuje.");
        if (user.DeletedAt is not null) return UserAdminResult.Fail("Smazaný uživatel se nedá upravovat.");
        var currentRole = (await users.GetRolesAsync(user)).FirstOrDefault();
        var self = CaseAccessService.UserId(actor) == id;

        if (self && (!isActive || role != Roles.Admin))
            return UserAdminResult.Fail("Vlastní účet nelze deaktivovat ani mu odebrat roli administrátora.");
        if (currentRole == Roles.Admin && user.IsActive && (!isActive || role != Roles.Admin) && await ActiveAdminCountAsync() <= 1)
            return UserAdminResult.Fail("V systému musí zůstat aspoň jeden aktivní administrátor.");

        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        var changed = new List<string>();
        if (user.FullName != fullName.Trim()) { user.FullName = fullName.Trim(); changed.Add("jméno"); }
        if (user.Email != email) { user.Email = email; changed.Add("e-mail"); }
        string? unitChange = null;
        if (profile?.Normalized() is { } p)
        {
            // Do auditu jen názvy polí, ne hodnoty – kromě útvaru (číselník, mění viditelnost případů).
            if (user.UnitId != p.UnitId)
            {
                PcrUnit? unit = null;
                if (p.UnitId is { } unitId && (unit = await db.PcrUnits.FirstOrDefaultAsync(u => u.Id == unitId)) is null)
                    return UserAdminResult.Fail("Zvolený útvar neexistuje.");
                if (unit is { IsActive: false })
                    return UserAdminResult.Fail("Zvolený útvar je neaktivní.");
                var oldName = user.UnitId is { } oldId ? await db.PcrUnits.Where(u => u.Id == oldId).Select(u => u.Name).FirstOrDefaultAsync() : null;
                unitChange = $"{oldName ?? "bez útvaru"} → {unit?.Name ?? "bez útvaru"}";
                user.UnitId = unit?.Id;
                user.Unit = unit?.Name;
                changed.Add("útvar");
            }
            if (user.ServiceNumber != p.ServiceNumber) { user.ServiceNumber = p.ServiceNumber; changed.Add("služební číslo"); }
            if (user.PhoneNumber != p.Phone) { user.PhoneNumber = p.Phone; changed.Add("telefon"); }
        }
        var signOut = false;
        if (user.IsActive != isActive) { user.IsActive = isActive; changed.Add(isActive ? "aktivován" : "deaktivován"); signOut = !isActive; }
        if (currentRole != role) { changed.Add($"role {currentRole}→{role}"); signOut = true; }
        string? groupsChange = null;
        if (groups is { } g && (g & (MmchGroups.Traffic | MmchGroups.General)) is var newGroups && newGroups != user.MmchGroups)
        {
            groupsChange = $"{Infrastructure.CaseDisplay.GroupsLabel(user.MmchGroups)} → {Infrastructure.CaseDisplay.GroupsLabel(newGroups)}";
            user.MmchGroups = newGroups;
            changed.Add("skupiny MMCH");
            signOut = true;
        }
        if (changed.Count == 0) return new(true);

        var res = await users.UpdateAsync(user);
        if (!res.Succeeded) return UserAdminResult.Fail(string.Join(" ", res.Errors.Select(e => e.Description)));
        if (currentRole != role)
        {
            if (currentRole is not null) await users.RemoveFromRoleAsync(user, currentRole);
            await users.AddToRoleAsync(user, role);
        }
        if (signOut) await users.UpdateSecurityStampAsync(user);
        if (currentRole != role)
        {
            outbox.EnqueueSecurityNotice("změna role", user.UserName!, $"{currentRole ?? "žádná"} → {role}", Actor, "web");
            audit.Add(AuditService.Actions.UserRoleChanged, target: user.UserName, detail: $"{currentRole ?? "žádná"}→{role}");
        }
        if (groupsChange is not null)
        {
            outbox.EnqueueSecurityNotice("změna skupin MMCH", user.UserName!, groupsChange, Actor, "web");
            audit.Add(AuditService.Actions.UserGroupsChanged, target: user.UserName, detail: groupsChange);
        }
        if (unitChange is not null)
        {
            // Útvar mění, které případy PČR uživatel vidí (platí okamžitě – čte se z DB při každém dotazu).
            outbox.EnqueueSecurityNotice("změna útvaru PČR", user.UserName!, unitChange, Actor, "web");
            audit.Add(AuditService.Actions.UserUnitChanged, target: user.UserName, detail: unitChange);
        }
        await audit.WriteAsync(AuditService.Actions.UserUpdated, target: user.UserName, detail: "změněno: " + string.Join(", ", changed));
        if (currentRole != role || groupsChange is not null || unitChange is not null) signal.Notify();
        return new(true);
    }

    public async Task<UserAdminResult> ResetPasswordAsync(Guid id)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return UserAdminResult.Fail("Uživatel neexistuje.");
        if (user.DeletedAt is not null) return UserAdminResult.Fail("Smazanému uživateli nelze resetovat heslo.");
        var password = CliCommands.GeneratePasswordFor(user.UserName, user.FullName);
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var res = await users.ResetPasswordAsync(user, token, password);
        if (!res.Succeeded) return UserAdminResult.Fail(string.Join(" ", res.Errors.Select(e => e.Description)));
        user.MustChangePassword = true;
        await users.UpdateAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await users.UpdateSecurityStampAsync(user); // odhlásí existující relace
        outbox.EnqueueSecurityNotice("reset hesla", user.UserName!, "nové dočasné heslo, povinná změna při přihlášení", Actor, "web");
        await audit.WriteAsync(AuditService.Actions.PasswordReset, target: user.UserName);
        signal.Notify();
        return new(true, TemporaryPassword: password);
    }

    public async Task<UserAdminResult> UnlockAsync(Guid id)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || user.DeletedAt is not null) return UserAdminResult.Fail("Uživatel neexistuje.");
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await audit.WriteAsync(AuditService.Actions.UserUnlocked, target: user.UserName);
        return new(true);
    }

    public const string DeletedPrefix = "smazany-";
    public const string DeletedName = "Smazaný uživatel";

    /// <summary>Vlastní přihlašování a relace uživatele – tyto auditní záznamy nejsou „vazbou“ bránící úplnému smazání.</summary>
    public static readonly string[] OwnSessionActions =
    [
        AuditService.Actions.LoginSuccess, AuditService.Actions.LoginFailed, AuditService.Actions.LoginRateLimited,
        AuditService.Actions.Logout, AuditService.Actions.SessionExpired, AuditService.Actions.PasswordChanged,
    ];

    /// <summary>Vazby účtu na data (případy, předání, převzetí, evidence, historie, audit kromě vlastního přihlašování).</summary>
    public async Task<IReadOnlyList<string>> LinksAsync(Guid id)
    {
        var links = new List<string>();
        void Add(string what, int n) { if (n > 0) links.Add($"{what} {n}"); }
        Add("založené případy", await db.Cases.CountAsync(c => c.CreatedById == id));
        Add("převzaté případy", await db.Cases.CountAsync(c => c.ReceivedById == id));
        Add("předání", await db.Handovers.CountAsync(h => h.SubmittedById == id));
        Add("nahrané soubory", await db.Attachments.CountAsync(a => a.UploadedById == id));
        Add("interní evidence MMCH", await db.MmchCaseInfos.CountAsync(m => m.UpdatedById == id));
        Add("změny data skartace", await db.ShredYearChanges.CountAsync(x => x.ChangedById == id));
        Add("změny druhu přestupku", await db.OffenseKindChanges.CountAsync(x => x.ChangedById == id));
        Add("záznamy v auditu", await db.AuditEvents.CountAsync(e => e.UserId == id && !OwnSessionActions.Contains(e.Action)));
        return links;
    }

    /// <summary>
    /// Smazání uživatele (0.11.0). Bez vazeb se účet smaže úplně (role, historie hesel kaskádou; auditní záznamy
    /// přihlašování zůstanou s původním loginem v textu). S vazbami se anonymizuje: login „smazany-&lt;id&gt;“, jméno
    /// „Smazaný uživatel“, bez e-mailu, telefonu, profilu, hesla, skupin a role, trvale zablokovaný a odhlášený.
    /// Nelze smazat sám sebe ani posledního aktivního administrátora. Potvrzení = přesně napsaný login.
    /// </summary>
    public async Task<UserAdminResult> DeleteAsync(ClaimsPrincipal actor, Guid id, string? confirmUserName)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return UserAdminResult.Fail("Uživatel neexistuje.");
        if (user.DeletedAt is not null) return UserAdminResult.Fail("Uživatel už je smazaný.");
        if (!string.Equals(confirmUserName?.Trim(), user.UserName, StringComparison.Ordinal))
            return UserAdminResult.Fail("Pro potvrzení napište přesně přihlašovací jméno uživatele.");
        if (CaseAccessService.UserId(actor) == id)
            return UserAdminResult.Fail("Vlastní účet nelze smazat.");
        var roles = await users.GetRolesAsync(user);
        if (roles.Contains(Roles.Admin) && user.IsActive && await ActiveAdminCountAsync() <= 1)
            return UserAdminResult.Fail("Nelze smazat posledního aktivního administrátora.");

        var original = user.UserName!;
        var role = roles.FirstOrDefault() ?? "žádná";
        var links = await LinksAsync(id);
        if (links.Count == 0)
        {
            var res = await users.DeleteAsync(user);
            if (!res.Succeeded) return UserAdminResult.Fail(string.Join(" ", res.Errors.Select(e => e.Description)));
            outbox.EnqueueSecurityNotice("smazání účtu", original, $"role {role}; účet bez vazeb smazán úplně", Actor, "web");
            await audit.WriteAsync(AuditService.Actions.UserDeleted, target: original, detail: $"role {role}; bez vazeb – smazán úplně");
            signal.Notify();
            return new(true);
        }

        var newLogin = DeletedPrefix + id.ToString("N")[..8];
        var removed = await users.RemovePasswordAsync(user);
        if (!removed.Succeeded) return UserAdminResult.Fail(string.Join(" ", removed.Errors.Select(e => e.Description)));
        if (roles.Count > 0) await users.RemoveFromRolesAsync(user, roles);
        user.UserName = newLogin;
        user.FullName = DeletedName;
        user.Email = null;
        user.EmailConfirmed = false;
        user.PhoneNumber = null;
        user.Unit = null;
        user.UnitId = null;
        user.ServiceNumber = null;
        user.MmchGroups = MmchGroups.None;
        user.IsActive = false;
        user.MustChangePassword = false;
        user.DeletedAt = time.GetUtcNow();
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        var upd = await users.UpdateAsync(user);
        if (!upd.Succeeded) return UserAdminResult.Fail(string.Join(" ", upd.Errors.Select(e => e.Description)));
        await users.UpdateSecurityStampAsync(user); // odhlásí případné relace
        await db.PasswordHistory.Where(h => h.UserId == id).ExecuteDeleteAsync();
        outbox.EnqueueSecurityNotice("anonymizace účtu", original, $"role {role}; účet má vazby, anonymizován jako {newLogin}", Actor, "web");
        await audit.WriteAsync(AuditService.Actions.UserAnonymized, target: original,
            detail: $"role {role}; vazby: {string.Join(", ", links)}; nový login {newLogin}");
        signal.Notify();
        return new(true);
    }

    /// <summary>Jaká avíza uživatel dostává (detail uživatele v administraci). Warn = nedostává, ač by mohl.</summary>
    public sealed record NoticeInfo(string Text, bool Warn = false);

    public IReadOnlyList<NoticeInfo> NoticesFor(AppUser u, string? role)
    {
        var list = new List<NoticeInfo>();
        if (u.DeletedAt is not null) return [new("Smazaný účet – žádná avíza.")];
        var email = string.IsNullOrWhiteSpace(u.Email) ? null : u.Email.Trim();
        if (!u.IsActive) list.Add(new("Účet je neaktivní – avíza o případech nedostává.", true));
        if (email is null) list.Add(new("Účet nemá e-mail – žádná avíza nedostává.", true));
        if (role == Roles.Mmch)
        {
            if (u.MmchGroups == MmchGroups.None)
                list.Add(new("Nemá žádnou skupinu MMCH – avíza o předání nedostává.", true));
            else if (u.IsActive && email is not null)
            {
                var kinds = new List<string>();
                if (u.MmchGroups.HasFlag(MmchGroups.Traffic)) kinds.Add(Infrastructure.CaseDisplay.KindLabel(OffenseKind.Traffic));
                if (u.MmchGroups.HasFlag(MmchGroups.General)) kinds.Add(Infrastructure.CaseDisplay.KindLabel(OffenseKind.General));
                kinds.Add(Infrastructure.CaseDisplay.KindLabel(OffenseKind.Unspecified));
                list.Add(new($"Avízo o novém předání (skupiny {Infrastructure.CaseDisplay.GroupsLabel(u.MmchGroups)}): druhy {string.Join(", ", kinds)} – nejvýše 1 e-mail na případ."));
                list.Add(new("Avízo, když MMCH případ zařadí nebo přeřadí do jeho skupiny (pokud avízo k případu ještě nedostal)."));
                list.Add(new("Týdenní souhrn případů ke skartaci jeho skupin."));
            }
        }
        if (email is not null)
        {
            list.Add(new("Upozornění „Vaše heslo bylo změněno“ po změně vlastního hesla."));
            if (outbox.SecurityRecipients().Contains(email, StringComparer.OrdinalIgnoreCase))
                list.Add(new("Bezpečnostní avíza o změnách účtů (adresa je v NOTIFY_SECURITY_RECIPIENTS)."));
            if (outbox.RecipientsFor(OffenseKind.Unspecified).Contains(email, StringComparer.OrdinalIgnoreCase))
                list.Add(new("Adresa je i mezi záložními příjemci avíz (NOTIFY_*) – použijí se jen pro skupinu bez členů."));
        }
        return list;
    }

    public Task<int> ActiveAdminCountAsync() =>
        (from u in db.Users
         join ur in db.UserRoles on u.Id equals ur.UserId
         join r in db.Roles on ur.RoleId equals r.Id
         where r.Name == Roles.Admin && u.IsActive
         select u.Id).CountAsync();
}
