using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>Řádek přehledu – jen technické údaje (číslo předání, druh, data, stav), bez obsahu případu.</summary>
public record RetentionRow(Guid Id, string? HandoverNumber, OffenseKind Kind, DateTimeOffset? SubmittedAt, DateOnly? ShredDate, int ShredYear,
    bool YearChangedByMmch, CaseStatus Status, bool Hold, string? HoldReason, RetentionState State);

/// <summary>
/// Skartační přehled administrace: počty, režim a poslední běh úlohy, pozastavení skartace. Výmaz provádí jen
/// denní úloha – žádné tlačítko pro výmaz.
/// </summary>
public class RetentionModel(AppDbContext db, RetentionService retention, ShredJob job) : PageModel
{
    public const int Limit = 500;
    public ShredOptions Options => retention.Options;
    public ShredMode Mode => job.Mode;

    [BindProperty(SupportsGet = true)] public string? Stav { get; set; }
    [BindProperty] public string? Reason { get; set; }

    public IReadOnlyList<RetentionRow> Rows { get; private set; } = [];
    public int Due { get; private set; }
    public int Deletable { get; private set; }
    public int NotReceived { get; private set; }
    public int Upcoming { get; private set; }
    public int Held { get; private set; }
    public int PurgedTotal { get; private set; }
    public ShredRun? LastRun { get; private set; }
    public ShredRun? LastLiveRun { get; private set; }
    public DateOnly Today => retention.Today;

    public async Task OnGetAsync()
    {
        Due = await retention.Due().CountAsync();
        Deletable = await retention.Deletable().CountAsync();
        NotReceived = await retention.Due().CountAsync(c => !c.RetentionHold && c.Status != CaseStatus.Received);
        var today = Today;
        Upcoming = await retention.DueOrUpcoming(db.Cases).CountAsync(c => c.ShredDate > today);
        Held = await db.Cases.CountAsync(c => c.RetentionHold && c.Status != CaseStatus.Draft);
        PurgedTotal = await db.AuditEvents.CountAsync(e => e.Action == AuditService.Actions.RetentionPurged);
        LastRun = await db.ShredRuns.AsNoTracking().OrderByDescending(r => r.Id).FirstOrDefaultAsync();
        LastLiveRun = await db.ShredRuns.AsNoTracking().Where(r => !r.DryRun).OrderByDescending(r => r.Id).FirstOrDefaultAsync();

        var sent = db.Cases.Where(c => c.Status != CaseStatus.Draft);
        var q = Stav switch
        {
            "termin" => retention.DueOrUpcoming(db.Cases),
            "pozastavene" => sent.Where(c => c.RetentionHold),
            _ => sent,
        };
        var rows = await q.OrderBy(c => c.ShredDate).ThenBy(c => c.Handover!.SubmittedAt).Take(Limit)
            .Select(c => new
            {
                c.Id, Number = c.Handover != null ? c.Handover.Number : null, Kind = c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind,
                SubmittedAt = c.Handover != null ? (DateTimeOffset?)c.Handover.SubmittedAt : null, c.ShredDate,
                Year = c.MmchInfo != null && c.MmchInfo.ShredYearOverride != null ? c.MmchInfo.ShredYearOverride.Value : c.ShredYear,
                Changed = c.MmchInfo != null && c.MmchInfo.ShredYearOverride != null,
                c.Status, c.RetentionHold, c.RetentionHoldReason,
            }).AsNoTracking().ToListAsync();
        Rows = rows.Select(r => new RetentionRow(r.Id, r.Number, r.Kind, r.SubmittedAt, r.ShredDate, r.Year, r.Changed, r.Status, r.RetentionHold,
            r.RetentionHoldReason, retention.StateOf(r.Status, r.RetentionHold, r.ShredDate))).ToList();
    }

    public async Task<IActionResult> OnPostHoldAsync(Guid id)
    {
        TempData["Message"] = await retention.SetHoldAsync(id, true, Reason)
            ? "Skartace případu byla pozastavena."
            : $"Skartaci nelze pozastavit – vyplňte důvod (nejvýše {RetentionService.HoldReasonMax} znaků); případ musí být odeslaný.";
        return RedirectToPage(new { stav = Stav });
    }

    public async Task<IActionResult> OnPostReleaseAsync(Guid id)
    {
        TempData["Message"] = await retention.SetHoldAsync(id, false, null) ? "Pozastavení skartace bylo zrušeno." : "Pozastavení nelze zrušit.";
        return RedirectToPage(new { stav = Stav });
    }

    public static string ModeText(ShredMode m) => ShredJob.ModeText(m);
}
