using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Společné načítání případu pro stránky průvodce PČR.</summary>
public abstract class PcrCasePageModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time) : PageModel
{
    protected AppDbContext Db => db;
    protected AuditService Audit => audit;
    protected TimeProvider Time => time;
    protected Guid CurrentUserId => CaseAccessService.UserId(User);

    public Case Case { get; private set; } = null!;

    /// <summary>Jméno autora, když případ založil jiný uživatel útvaru (null = vlastní případ).</summary>
    public string? ColleagueName { get; private set; }
    /// <summary>Smazat rozpracovaný případ smí jen jeho autor (kolegové z útvaru ho mohou upravovat a odeslat).</summary>
    public bool CanDelete => ColleagueName is null;

    /// <summary>
    /// Načte případ viditelný pro uživatele. Nedostupný → 404 a audit pokusu.
    /// S <paramref name="requireEditable"/> přesměruje odeslaný (zamčený) případ na detail jen pro čtení.
    /// Vrací null, když lze pokračovat.
    /// </summary>
    protected async Task<IActionResult?> LoadAsync(Guid id, bool requireEditable, bool includeAttachments = false)
    {
        var c = await access.FindForPcrAsync(User, id, includeAttachments);
        if (c is null)
        {
            await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: id, target: Request.Path.Value, success: false);
            return NotFound();
        }
        Case = c;
        if (requireEditable && !CaseAccessService.PcrCanEdit(c))
            return RedirectToPage("/Pcr/Cases/Detail", new { id });
        if (c.CreatedById != CurrentUserId)
        {
            ColleagueName = await db.Users.Where(u => u.Id == c.CreatedById).Select(u => u.FullName).FirstOrDefaultAsync() ?? "";
            // Otevření konceptu jiného uživatele (viditelnost podle útvaru) – audit přístupu. Změny se auditují samy.
            if (requireEditable && HttpMethods.IsGet(Request.Method))
                await audit.WriteAsync(AuditService.Actions.CaseViewed, caseId: id, target: c.CaseNumber, detail: "koncept jiného uživatele útvaru");
        }
        return null;
    }

    protected uint Version => db.Entry(Case).Property<uint>("xmin").CurrentValue;

    protected void ExpectVersion(uint version) => db.Entry(Case).Property<uint>("xmin").OriginalValue = version;

    public const string ConflictMessage =
        "Případ mezitím změnil jiný uživatel nebo byl odeslán. Načtěte stránku znovu a změny zopakujte.";
}
