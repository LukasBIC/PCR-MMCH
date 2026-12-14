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
    /// Případy viditelné pro uživatele PČR: rozpracované podle Access:PcrVisibility (Own / Organization),
    /// odeslané jen při Access:PcrCanViewAfterSubmit (a ve stejném rozsahu viditelnosti).
    /// </summary>
    public IQueryable<Case> VisibleToPcr(ClaimsPrincipal user)
    {
        if (!user.IsInRole(Roles.Pcr))
            return db.Cases.Where(_ => false);

        var uid = UserId(user);
        var q = db.Cases.AsQueryable();
        if (!O.PcrVisibilityIsOrganization)
            q = q.Where(c => c.CreatedById == uid);
        if (!O.PcrCanViewAfterSubmit)
            q = q.Where(c => c.Status == CaseStatus.Draft);
        return q;
    }

    /// <summary>Případ, který PČR smí upravovat: viditelný a stále rozpracovaný.</summary>
    public static bool PcrCanEdit(Case c) => c.Status == CaseStatus.Draft && c.PurgedAt is null;

    public Task<Case?> FindForPcrAsync(ClaimsPrincipal user, Guid id, bool includeAttachments = false, CancellationToken ct = default)
    {
        var q = VisibleToPcr(user);
        if (includeAttachments)
            q = q.Include(c => c.Attachments);
        return q.FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    /// <summary>Případy viditelné pro MMCH: všechny odeslané (i převzaté), nikdy rozpracované.</summary>
    public IQueryable<Case> VisibleToMmch(ClaimsPrincipal user) =>
        user.IsInRole(Roles.Mmch)
            ? db.Cases.Where(c => c.Status != CaseStatus.Draft)
            : db.Cases.Where(_ => false);

    public Task<Case?> FindForMmchAsync(ClaimsPrincipal user, Guid id, bool includeDetails = false, CancellationToken ct = default)
    {
        var q = VisibleToMmch(user);
        if (includeDetails)
            q = q.Include(c => c.Attachments).Include(c => c.Handover).Include(c => c.MmchInfo);
        return q.FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    /// <summary>Videa jsou pro MMCH dostupná jen u odeslaného a dosud neskartovaného případu.</summary>
    public static bool MmchCanAccessFiles(Case c) => c.Status != CaseStatus.Draft && c.PurgedAt is null;
}
