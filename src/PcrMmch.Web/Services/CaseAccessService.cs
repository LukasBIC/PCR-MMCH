using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

/// <summary>
/// Jediné místo s pravidly přístupu k případům (CLAUDE.md bod 3). Používají ho všechny stránky
/// a později i stahování souborů. Nepovolený přístup se navenek chová jako neexistující případ (404).
/// </summary>
public class CaseAccessService(AppDbContext db, IOptions<AccessOptions> options)
{
    private AccessOptions O => options.Value;

    public static Guid UserId(ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Uživatel není přihlášen."));

    /// <summary>
    /// Případy viditelné pro uživatele PČR podle Access:PcrVisibility: Own = jen vlastní; Unit = vlastní a případy
    /// založené v útvaru uživatele (útvar se čte z DB při každém dotazu – přeřazení platí okamžitě); Organization = všechny.
    /// Odeslané jen při Access:PcrCanViewAfterSubmit (ve stejném rozsahu). Soubory PČR nikdy nestahuje.
    /// </summary>
    public IQueryable<Case> VisibleToPcr(ClaimsPrincipal user)
    {
        if (!user.IsInRole(Roles.Pcr))
            return db.Cases.Where(_ => false);

        var uid = UserId(user);
        var q = db.Cases.AsQueryable();
        if (O.PcrVisibilityIsUnit)
        {
            var unit = db.Users.Where(u => u.Id == uid && u.IsActive && u.UnitId != null).Select(u => u.UnitId);
            q = q.Where(c => c.CreatedById == uid || (c.PcrUnitId != null && unit.Contains(c.PcrUnitId)));
        }
        else if (!O.PcrVisibilityIsOrganization)
            q = q.Where(c => c.CreatedById == uid);
        if (!O.PcrCanViewAfterSubmit)
            q = q.Where(c => c.Status == CaseStatus.Draft);
        return q;
    }

    /// <summary>Případ, který PČR smí upravovat: viditelný a stále rozpracovaný.</summary>
    public static bool PcrCanEdit(Case c) => c.Status == CaseStatus.Draft && c.PurgedAt is null;

    public Task<Case?> FindForPcrAsync(ClaimsPrincipal user, Guid id, bool includeAttachments = false, CancellationToken ct = default)
    {
        IQueryable<Case> q = VisibleToPcr(user).Include(c => c.Offenders);
        if (includeAttachments)
            q = q.Include(c => c.Attachments);
        return q.FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    /// <summary>
    /// Případy viditelné pro MMCH: odeslané (i převzaté), nikdy rozpracované, a jen druhu skupin uživatele
    /// (platný druh = zařazení MMCH, jinak údaj PČR). „Neurčeno“ vidí člen kterékoli skupiny; bez skupiny nic.
    /// Skupiny se čtou z databáze při každém dotazu – odebrání skupiny platí okamžitě, ne až po odhlášení.
    /// </summary>
    public IQueryable<Case> VisibleToMmch(ClaimsPrincipal user)
    {
        if (!user.IsInRole(Roles.Mmch))
            return db.Cases.Where(_ => false);
        var uid = UserId(user);
        var groups = db.Users.Where(u => u.Id == uid && u.IsActive).Select(u => u.MmchGroups);
        return db.Cases.Where(c => c.Status != CaseStatus.Draft && groups.Any(g => g != MmchGroups.None &&
            ((c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind) == OffenseKind.Unspecified
             || ((int)g & (int)(c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind)) != 0)));
    }

    /// <summary>Skupiny MMCH přihlášeného uživatele (aktuální stav v databázi).</summary>
    public Task<MmchGroups> MmchGroupsAsync(ClaimsPrincipal user, CancellationToken ct = default) =>
        user.IsInRole(Roles.Mmch)
            ? db.Users.Where(u => u.Id == UserId(user)).Select(u => u.MmchGroups).FirstOrDefaultAsync(ct)
            : Task.FromResult(MmchGroups.None);

    /// <summary>Skupina, do které případ daného druhu patří (Neurčeno = žádná konkrétní, vidí ho obě).</summary>
    public static MmchGroups GroupOf(OffenseKind kind) => kind switch
    {
        OffenseKind.Traffic => MmchGroups.Traffic,
        OffenseKind.General => MmchGroups.General,
        _ => MmchGroups.None,
    };

    public Task<Case?> FindForMmchAsync(ClaimsPrincipal user, Guid id, bool includeDetails = false, CancellationToken ct = default)
    {
        var q = VisibleToMmch(user);
        if (includeDetails)
            q = q.Include(c => c.Attachments).Include(c => c.Handover).Include(c => c.MmchInfo).Include(c => c.Offenders).AsSplitQuery();
        return q.FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    /// <summary>Videa jsou pro MMCH dostupná jen u odeslaného a dosud neskartovaného případu.</summary>
    public static bool MmchCanAccessFiles(Case c) => c.Status != CaseStatus.Draft && c.PurgedAt is null;
}
