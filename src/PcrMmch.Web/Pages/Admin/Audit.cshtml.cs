using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>Auditní log (jen ke čtení – tabulka je chráněna triggerem). Filtry a stránkování po 50.</summary>
public class AuditModel(AppDbContext db) : PageModel
{
    public const int PageSize = 50;

    [BindProperty(SupportsGet = true)] public string? Akce { get; set; }
    [BindProperty(SupportsGet = true)] public string? Uzivatel { get; set; }
    [BindProperty(SupportsGet = true)] public string? Objekt { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Od { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Do { get; set; }
    [BindProperty(SupportsGet = true)] public bool Neuspechy { get; set; }
    [BindProperty(SupportsGet = true)] public int Strana { get; set; } = 1;

    public IReadOnlyList<AuditEvent> Events { get; private set; } = [];
    public int Matching { get; private set; }
    public int Pages => Math.Max(1, (Matching + PageSize - 1) / PageSize);

    public async Task OnGetAsync()
    {
        var q = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrEmpty(Akce)) q = q.Where(e => e.Action == Akce);
        if (!string.IsNullOrWhiteSpace(Uzivatel)) q = q.Where(e => EF.Functions.ILike(e.UserName, Like(Uzivatel)));
        if (!string.IsNullOrWhiteSpace(Objekt))
        {
            var like = Like(Objekt);
            q = Guid.TryParse(Objekt.Trim(), out var caseId)
                ? q.Where(e => e.CaseId == caseId || EF.Functions.ILike(e.Target ?? "", like))
                : q.Where(e => EF.Functions.ILike(e.Target ?? "", like));
        }
        // Dny v pražském čase → UTC hranice.
        if (Od is { } od) { var from = Utc(od); q = q.Where(e => e.At >= from); }
        if (Do is { } d) { var to = Utc(d.AddDays(1)); q = q.Where(e => e.At < to); }
        if (Neuspechy) q = q.Where(e => !e.Success);

        Matching = await q.CountAsync();
        Strana = Math.Clamp(Strana, 1, Pages);
        Events = await q.OrderByDescending(e => e.Id).Skip((Strana - 1) * PageSize).Take(PageSize).ToListAsync();
    }

    public string PageUrl(int page) => QueryHelpers(new Dictionary<string, string?>
    {
        ["akce"] = Akce, ["uzivatel"] = Uzivatel, ["objekt"] = Objekt, ["od"] = Od?.ToString("yyyy-MM-dd"),
        ["do"] = Do?.ToString("yyyy-MM-dd"), ["neuspechy"] = Neuspechy ? "true" : null, ["strana"] = page.ToString(),
    });

    private static string QueryHelpers(Dictionary<string, string?> p) =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/Admin/Audit", p.Where(x => !string.IsNullOrEmpty(x.Value))!);

    private static DateTimeOffset Utc(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), AppTime.Zone), TimeSpan.Zero);

    private static string Like(string s)
    {
        s = s.Trim();
        if (s.Length > 100) s = s[..100];
        return "%" + s.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
    }
}
