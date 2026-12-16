using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>
/// Auditní log (jen ke čtení – tabulka je chráněna triggerem). Filtry a stránkování po 50,
/// export CSV podle filtru (handler Csv) a odkaz na tiskovou verzi (AuditPrint).
/// </summary>
public class AuditModel(AppDbContext db, AuditService audit, IConfiguration config, TimeProvider time) : PageModel
{
    public const int PageSize = 50;

    [BindProperty(SupportsGet = true)] public string? Akce { get; set; }
    [BindProperty(SupportsGet = true)] public string? Uzivatel { get; set; }
    [BindProperty(SupportsGet = true)] public string? Objekt { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Od { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Do { get; set; }
    [BindProperty(SupportsGet = true)] public bool Neuspechy { get; set; }
    [BindProperty(SupportsGet = true)] public string? Skupina { get; set; }
    [BindProperty(SupportsGet = true)] public string? Ucet { get; set; }
    [BindProperty(SupportsGet = true)] public int Strana { get; set; } = 1;

    public IReadOnlyList<AuditEvent> Events { get; private set; } = [];
    public HashSet<Guid> DeletedUsers { get; private set; } = [];
    public int Matching { get; private set; }
    public int Pages => Math.Max(1, (Matching + PageSize - 1) / PageSize);
    public int MaxRows => MaxExportRows(config);
    public AuditFilter Filter => new(Akce, Uzivatel, Objekt, Od, Do, Neuspechy, Skupina, Ucet);

    public static int MaxExportRows(IConfiguration config) =>
        Math.Max(1, config.GetValue("Audit:ExportMaxRows", AuditCsv.DefaultMaxRows));

    public async Task OnGetAsync()
    {
        var q = Filter.Apply(db.AuditEvents.AsNoTracking());
        Matching = await q.CountAsync();
        Strana = Math.Clamp(Strana, 1, Pages);
        Events = await q.OrderByDescending(e => e.Id).Skip((Strana - 1) * PageSize).Take(PageSize).ToListAsync();
        DeletedUsers = await AuditCsv.DeletedUsersAsync(db);
    }

    /// <summary>
    /// Export CSV všech záznamů podle filtru (nejnovější první, nejvýše MaxRows). Export se zapíše do auditu
    /// dřív, než začne přenos – i přerušené stažení je dohledatelné.
    /// </summary>
    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        var filter = Filter;
        var q = filter.Apply(db.AuditEvents.AsNoTracking());
        var total = await q.CountAsync(ct);
        var rows = Math.Min(total, MaxRows);
        audit.Add(AuditService.Actions.AuditExported, detail: ExportDetail(filter, rows, total, MaxRows));
        await db.SaveChangesAsync(ct);

        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileNameStar = AuditCsv.FileName(time.GetUtcNow()),
            FileName = AuditCsv.FileName(time.GetUtcNow()),
        }.ToString();
        Response.Headers.CacheControl = "no-store";
        if (total > rows) Response.Headers["X-Export-Truncated"] = $"{rows}/{total}";
        var kinds = await AuditCsv.CaseKindsAsync(db, ct);
        var deleted = await AuditCsv.DeletedUsersAsync(db, ct);
        await AuditCsv.WriteAsync(Response.Body, q.OrderByDescending(e => e.Id).Take(rows).AsAsyncEnumerable(), ct, kinds, deleted);
        return new EmptyResult();
    }

    public static string ExportDetail(AuditFilter filter, int rows, int total, int max) =>
        $"filtry: {filter.Describe()}; řádků: {rows}" + (total > rows ? $" z {total} (zkráceno na limit {max})" : "");

    public string PageUrl(int page) => Filter.Url("/Admin/Audit", new Dictionary<string, string?> { ["strana"] = page.ToString() });
    public string CsvUrl => Filter.Url("/Admin/Audit", new Dictionary<string, string?> { ["handler"] = "Csv" });
    public string PrintUrl => Filter.Url("/Admin/AuditPrint");
}
