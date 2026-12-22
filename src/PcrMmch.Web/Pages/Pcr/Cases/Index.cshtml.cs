using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Seznam případů PČR (rozpracované i odeslané) s vyhledáváním a filtrem stavu.</summary>
public class IndexModel(CaseAccessService access) : PageModel
{
    public const int PageSize = 100;

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Stav { get; set; }

    public IReadOnlyList<Case> Cases { get; private set; } = [];
    public int Total { get; private set; }
    public int Matching { get; private set; }

    public async Task OnGetAsync()
    {
        var all = access.VisibleToPcr(User);
        Total = await all.CountAsync();

        var q = Stav switch
        {
            "rozpracovane" => all.Where(c => c.Status == CaseStatus.Draft),
            "neprevzate" => all.Where(c => c.Status == CaseStatus.Submitted),
            "prevzate" => all.Where(c => c.Status == CaseStatus.Received),
            _ => all,
        };
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var term = Q.Trim();
            if (term.Length > 100) term = term[..100];
            var like = "%" + term.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            var isYear = int.TryParse(term, out var year);
            q = q.Where(c => EF.Functions.ILike(c.CaseNumber, like) || EF.Functions.ILike(c.Title, like)
                             || c.Offenders.Any(o => EF.Functions.ILike(o.Surname, like) || EF.Functions.ILike(o.GivenName ?? "", like))
                             || (isYear && c.InitialShredDate != null && c.InitialShredDate.Value.Year == year));
        }
        Matching = await q.CountAsync();
        Cases = await q.Include(c => c.Handover).Include(c => c.CreatedBy).Include(c => c.Offenders).AsSplitQuery().OrderByDescending(c => c.UpdatedAt).Take(PageSize).AsNoTracking().ToListAsync();
    }
}
