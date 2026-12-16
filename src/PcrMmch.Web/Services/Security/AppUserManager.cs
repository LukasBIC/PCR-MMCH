using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services.Security;

/// <summary>
/// UserManager, který při každém nastavení hesla (založení, změna, reset) zapíše hash do historie hesel
/// a ponechá jen posledních <see cref="PasswordPolicy.HistoryCount"/>.
/// Pozn.: ChangePasswordAsync/ResetPasswordAsync/AddPasswordAsync volají interní přetížení UpdatePasswordHash,
/// proto se změna hashe zachytí až v UpdateUserAsync (každá z nich ho volá) a v CreateAsync.
/// </summary>
public class AppUserManager(
    IUserStore<AppUser> store, IOptions<IdentityOptions> optionsAccessor, IPasswordHasher<AppUser> passwordHasher,
    IEnumerable<IUserValidator<AppUser>> userValidators, IEnumerable<IPasswordValidator<AppUser>> passwordValidators,
    ILookupNormalizer keyNormalizer, IdentityErrorDescriber errors, IServiceProvider services, ILogger<UserManager<AppUser>> logger,
    AppDbContext db, TimeProvider time)
    : UserManager<AppUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    public override async Task<IdentityResult> CreateAsync(AppUser user)
    {
        var result = await base.CreateAsync(user);
        if (result.Succeeded && !string.IsNullOrEmpty(user.PasswordHash))
        {
            await AddHistoryAsync(user.Id, user.PasswordHash);
            await db.SaveChangesAsync(CancellationToken);
        }
        return result;
    }

    protected override async Task<IdentityResult> UpdateUserAsync(AppUser user)
    {
        var entry = db.Entry(user);
        var hash = user.PasswordHash;
        var changed = entry.State is EntityState.Unchanged or EntityState.Modified
                      && !string.IsNullOrEmpty(hash)
                      && !string.Equals(entry.Property(u => u.PasswordHash).OriginalValue, hash, StringComparison.Ordinal);
        if (!changed) return await base.UpdateUserAsync(user);

        // Historie se uloží spolu s účtem (stejný DbContext, jedno SaveChanges v UserStore).
        var added = await AddHistoryAsync(user.Id, hash!);
        var result = await base.UpdateUserAsync(user);
        if (!result.Succeeded)
            foreach (var e in added) db.Entry(e).State = e.Id == 0 ? EntityState.Detached : EntityState.Unchanged;
        return result;
    }

    /// <summary>Přidá hash do historie a označí ke smazání starší než posledních HistoryCount. Vrací změněné záznamy.</summary>
    private async Task<List<PasswordHistory>> AddHistoryAsync(Guid userId, string hash)
    {
        var row = new PasswordHistory { UserId = userId, PasswordHash = hash, CreatedAt = time.GetUtcNow() };
        db.PasswordHistory.Add(row);
        var old = await db.PasswordHistory.Where(h => h.UserId == userId).OrderByDescending(h => h.Id)
            .Skip(PasswordPolicy.HistoryCount - 1).ToListAsync(CancellationToken);
        db.PasswordHistory.RemoveRange(old);
        return [row, .. old];
    }
}
