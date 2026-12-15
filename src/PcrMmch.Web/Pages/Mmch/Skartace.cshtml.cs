using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Mmch;

/// <summary>
/// „K výmazu“ pro MMCH: případy viditelné uživateli (podle skupin) po termínu skartace a s termínem do
/// Shred:WarnDays dní. Výmaz provádí jen denní úloha; tady se jen upozorňuje.
/// </summary>
public class SkartaceModel(CaseAccessService access, RetentionService retention) : PageModel
{
    public record Row(Guid Id, string Number, string CaseNumber, OffenseKind Kind, DateTimeOffset SubmittedAt, DateOnly ShredDate, RetentionState State, int DaysLeft);

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public int WarnDays => retention.Options.WarnDays;
    public int Overdue => Rows.Count(r => r.DaysLeft <= 0);
    public int NotReceived => Rows.Count(r => r.State == RetentionState.NotReceived);

    public async Task OnGetAsync()
    {
        var today = retention.Today;
        var rows = await retention.DueOrUpcoming(access.VisibleToMmch(User)).AsNoTracking()
            .OrderBy(c => c.ShredDate)
            .Select(c => new
            {
                c.Id, Number = c.Handover!.Number, c.CaseNumber,
                Kind = c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind,
                c.Handover.SubmittedAt, ShredDate = c.ShredDate!.Value, c.Status, c.RetentionHold,
            }).ToListAsync();
        Rows = rows.Select(r => new Row(r.Id, r.Number, r.CaseNumber, r.Kind, r.SubmittedAt, r.ShredDate,
            retention.StateOf(r.Status, r.RetentionHold, r.ShredDate), r.ShredDate.DayNumber - today.DayNumber)).ToList();
    }
}
