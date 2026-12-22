using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Mmch.Cases;

/// <summary>Přijaté případy MMCH s vyhledáváním (ČJ, číslo předání, eSPIS, název, přestupce, rok) a filtrem stavu.</summary>
public class IndexModel(CaseAccessService access) : PageModel
{
    public const int PageSize = 100;

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Stav { get; set; }
    /// <summary>Filtr druhu přestupku: dopravni / obecny / neurceno (platný druh).</summary>
    [BindProperty(SupportsGet = true)] public string? Druh { get; set; }

    public IReadOnlyList<Case> Cases { get; private set; } = [];
    public int Total { get; private set; }
    public int Matching { get; private set; }

    public async Task OnGetAsync()
    {
        var all = access.VisibleToMmch(User);
        Total = await all.CountAsync();
        var q = Stav switch
        {
            "neprevzate" => all.Where(c => c.Status == CaseStatus.Submitted),
            "prevzate" => all.Where(c => c.Status == CaseStatus.Received),
            _ => all,
        };
        if (Infrastructure.CaseDisplay.KindFromSlug(Druh) is { } kind)
            q = q.Where(c => (c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind) == kind);
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var term = Q.Trim();
            if (term.Length > 100) term = term[..100];
            var like = "%" + term.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            var isYear = int.TryParse(term, out var year);
            q = q.Where(c => EF.Functions.ILike(c.CaseNumber, like) || EF.Functions.ILike(c.Title, like)
                             || c.Offenders.Any(o => EF.Functions.ILike(o.Surname, like) || EF.Functions.ILike(o.GivenName ?? "", like))
                             || (isYear && c.ShredDate != null && c.ShredDate.Value.Year == year)
                             || (c.Handover != null && EF.Functions.ILike(c.Handover.Number, like))
                             || (c.MmchInfo != null && c.MmchInfo.EspisNumber != null && EF.Functions.ILike(c.MmchInfo.EspisNumber, like)));
        }
        Matching = await q.CountAsync();
        Cases = await Recent(q).Take(PageSize).ToListAsync();
    }

    /// <summary>Seřazeno od posledního předání, s údaji potřebnými pro tabulku.</summary>
    public static IQueryable<Case> Recent(IQueryable<Case> q) =>
        q.Include(c => c.Handover).Include(c => c.MmchInfo).Include(c => c.Offenders).Include(c => c.Attachments.Where(a => a.Status == AttachmentStatus.Complete))
            .OrderByDescending(c => c.Handover!.SubmittedAt).AsNoTracking().AsSplitQuery();
}
