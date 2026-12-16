using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>
/// Tisková verze auditu (A4 na šířku): všechny záznamy podle filtru (nejvýše Audit:ExportMaxRows), hlavička
/// s filtry, kdo a kdy tiskl. Otevření tiskové verze se zapíše do auditu (vlastní tisk prohlížeče aplikace nevidí).
/// </summary>
public class AuditPrintModel(AppDbContext db, AuditService audit, IConfiguration config, TimeProvider time) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Akce { get; set; }
    [BindProperty(SupportsGet = true)] public string? Uzivatel { get; set; }
    [BindProperty(SupportsGet = true)] public string? Objekt { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Od { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Do { get; set; }
    [BindProperty(SupportsGet = true)] public bool Neuspechy { get; set; }
    [BindProperty(SupportsGet = true)] public string? Skupina { get; set; }
    [BindProperty(SupportsGet = true)] public string? Ucet { get; set; }

    public AuditFilter Filter => new(Akce, Uzivatel, Objekt, Od, Do, Neuspechy, Skupina, Ucet);
    public List<AuditEvent> Events { get; private set; } = [];
    public Dictionary<Guid, Domain.OffenseKind> Kinds { get; private set; } = [];
    public HashSet<Guid> DeletedUsers { get; private set; } = [];
    public int Total { get; private set; }
    public int MaxRows { get; private set; }
    public DateTimeOffset PrintedAt { get; private set; }
    public string PrintedBy { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        MaxRows = AuditModel.MaxExportRows(config);
        var q = Filter.Apply(db.AuditEvents.AsNoTracking());
        Total = await q.CountAsync(ct);
        Events = await q.OrderByDescending(e => e.Id).Take(MaxRows).ToListAsync(ct);
        Kinds = await AuditCsv.CaseKindsAsync(db, ct);
        DeletedUsers = await AuditCsv.DeletedUsersAsync(db, ct);
        PrintedAt = time.GetUtcNow();
        var name = User.Identity?.Name ?? "";
        var full = User.FindFirst(AppClaims.FullName)?.Value;
        PrintedBy = string.IsNullOrWhiteSpace(full) || full == name ? name : $"{full} ({name})";

        audit.Add(AuditService.Actions.AuditPrinted, detail: AuditModel.ExportDetail(Filter, Events.Count, Total, MaxRows));
        await db.SaveChangesAsync(ct);
        return Page();
    }
}
