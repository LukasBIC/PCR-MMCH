using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services.Security;

/// <summary>
/// Pravidla hesel podle ZoKB (vyhláška č. 82/2018 Sb., § 18): nejméně 12 znaků, alespoň 3 ze 4 skupin znaků
/// (malá písmena, velká písmena, číslice, speciální znaky), heslo neobsahuje přihlašovací jméno ani jméno uživatele
/// a neshoduje se s žádným z posledních 5 hesel. Platí pro změnu hesla uživatelem, povinnou změnu po resetu i pro
/// dočasná hesla generovaná administrátorem.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 12;
    public const int MaxLength = 256;
    public const int RequiredGroups = 3;
    public const int HistoryCount = 5;
    /// <summary>Části jména kratší než tento počet znaků se nekontrolují (např. „Al“ by vylučovalo příliš mnoho hesel).</summary>
    public const int MinNamePart = 3;

    /// <summary>Text pravidel do nápovědy u formulářů (stejná pravidla kontroluje server).</summary>
    public static readonly string[] Rules =
    [
        $"alespoň {MinLength} znaků",
        $"alespoň {RequiredGroups} ze 4 skupin: malá písmena, velká písmena, číslice, speciální znaky (např. ! ? - _ . +)",
        "nesmí obsahovat vaše přihlašovací jméno ani jméno či příjmení",
        $"nesmí být stejné jako některé z vašich posledních {HistoryCount} hesel",
    ];

    public static int GroupCount(string password)
    {
        bool lower = false, upper = false, digit = false, special = false;
        foreach (var ch in password)
        {
            if (char.IsLower(ch)) lower = true;
            else if (char.IsUpper(ch)) upper = true;
            else if (char.IsDigit(ch)) digit = true;
            else special = true;
        }
        return (lower ? 1 : 0) + (upper ? 1 : 0) + (digit ? 1 : 0) + (special ? 1 : 0);
    }

    /// <summary>Bez diakritiky a velikosti písmen („Šťastná“ = „stastna“).</summary>
    public static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    /// <summary>Části, které heslo nesmí obsahovat: login (celý i jeho části oddělené tečkou apod.) a slova jména.</summary>
    public static IEnumerable<string> ForbiddenParts(string? userName, string? fullName)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(userName))
        {
            parts.Add(userName);
            parts.AddRange(userName.Split(['.', '-', '_', '@', ' '], StringSplitOptions.RemoveEmptyEntries));
        }
        if (!string.IsNullOrWhiteSpace(fullName))
            parts.AddRange(fullName.Split([' ', '-', '.', ','], StringSplitOptions.RemoveEmptyEntries));
        return parts.Select(Fold).Where(p => p.Length >= MinNamePart).Distinct();
    }

    /// <summary>Chyby podle pravidel bez historie (ta vyžaduje databázi).</summary>
    public static List<IdentityError> Check(string password, string? userName, string? fullName)
    {
        var errors = new List<IdentityError>();
        if (password.Length < MinLength)
            errors.Add(new() { Code = "ZokbLength", Description = $"Heslo musí mít alespoň {MinLength} znaků." });
        if (password.Length > MaxLength)
            errors.Add(new() { Code = "ZokbTooLong", Description = $"Heslo může mít nejvýše {MaxLength} znaků." });
        if (GroupCount(password) < RequiredGroups)
            errors.Add(new() { Code = "ZokbGroups", Description = "Heslo musí obsahovat alespoň 3 ze 4 skupin znaků: malá písmena, velká písmena, číslice, speciální znaky." });
        var folded = Fold(password);
        if (ForbiddenParts(userName, fullName).Any(folded.Contains))
            errors.Add(new() { Code = "ZokbContainsName", Description = "Heslo nesmí obsahovat přihlašovací jméno ani jméno či příjmení." });
        return errors;
    }
}

/// <summary>Validátor Identity: pravidla ZoKB včetně posledních 5 hesel (aktuální hash + historie).</summary>
public class ZokbPasswordValidator(AppDbContext db) : IPasswordValidator<AppUser>
{
    public async Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password)
    {
        password ??= "";
        var errors = PasswordPolicy.Check(password, user.UserName, user.FullName);
        if (errors.Count == 0 && await InHistoryAsync(manager, user, password))
            errors.Add(new() { Code = "ZokbHistory", Description = $"Heslo nesmí být stejné jako některé z posledních {PasswordPolicy.HistoryCount} hesel." });
        return errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    private async Task<bool> InHistoryAsync(UserManager<AppUser> manager, AppUser user, string password)
    {
        var hashes = user.Id == Guid.Empty ? [] : await db.PasswordHistory.AsNoTracking().Where(h => h.UserId == user.Id)
            .OrderByDescending(h => h.Id).Take(PasswordPolicy.HistoryCount).Select(h => h.PasswordHash).ToListAsync();
        if (!string.IsNullOrEmpty(user.PasswordHash)) hashes.Add(user.PasswordHash);
        return hashes.Distinct().Any(h => manager.PasswordHasher.VerifyHashedPassword(user, h, password) != PasswordVerificationResult.Failed);
    }
}
