using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services.Admin;

/// <summary>Profil předávajícího (útvar, služební číslo, telefon) – uvádí se v předávacím protokolu.</summary>
public record UserProfile(string? Unit, string? ServiceNumber, string? Phone)
{
    public UserProfile Normalized() => new(Clean(Unit), Clean(ServiceNumber), Clean(Phone));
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
        userName = userName.Trim();
        if (await users.FindByNameAsync(userName) is not null)
            return UserAdminResult.Fail("Uživatel s tímto přihlašovacím jménem už existuje.");

        var password = CliCommands.GeneratePassword();
        var user = new AppUser
        {
            UserName = userName,
            FullName = fullName.Trim(),
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            IsActive = true,
            MustChangePassword = true,
            CreatedAt = time.GetUtcNow(),
            LockoutEnabled = true,
            Unit = profile.Unit,
            ServiceNumber = profile.ServiceNumber,
            PhoneNumber = profile.Phone,
            MmchGroups = groups & (MmchGroups.Traffic | MmchGroups.General),
        };
        var res = await users.CreateAsync(user, password);
        if (!res.Succeeded)
            return UserAdminResult.Fail(string.Join(" ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        var groupText = role == Roles.Mmch ? $"; skupiny {Infrastructure.CaseDisplay.GroupsLabel(user.MmchGroups)}" : "";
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
        if (profile?.Normalized() is { } p)
        {
            // Do auditu jen názvy polí, ne hodnoty.
            if (user.Unit != p.Unit) { user.Unit = p.Unit; changed.Add("útvar"); }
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
        await audit.WriteAsync(AuditService.Actions.UserUpdated, target: user.UserName, detail: "změněno: " + string.Join(", ", changed));
        if (currentRole != role || groupsChange is not null) signal.Notify();
        return new(true);
    }

    public async Task<UserAdminResult> ResetPasswordAsync(Guid id)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return UserAdminResult.Fail("Uživatel neexistuje.");
        var password = CliCommands.GeneratePassword();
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
        if (user is null) return UserAdminResult.Fail("Uživatel neexistuje.");
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await audit.WriteAsync(AuditService.Actions.UserUnlocked, target: user.UserName);
        return new(true);
    }

    public Task<int> ActiveAdminCountAsync() =>
        (from u in db.Users
         join ur in db.UserRoles on u.Id equals ur.UserId
         join r in db.Roles on ur.RoleId equals r.Id
         where r.Name == Roles.Admin && u.IsActive
         select u.Id).CountAsync();
}
