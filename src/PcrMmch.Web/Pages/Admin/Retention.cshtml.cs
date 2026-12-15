using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>Řádek přehledu – jen technické údaje, bez názvu případu a údajů o přestupci.</summary>
/// <summary><paramref name="ShredYear"/> = platný rok; <paramref name="PcrShredYear"/> = původní rok PČR, pokud ho MMCH změnila.</summary>
public record RetentionRow(Guid Id, string? HandoverNumber, string CaseNumber, int ShredYear, CaseStatus Status, bool Hold,
    string? HoldReason, DateTimeOffset? PurgedAt, long Bytes, int Files, RetentionState State, int? PcrShredYear = null);

/// <summary>Skartační přehled: dry-run kandidátů, pozastavení skartace, ruční výmaz jen při Retention:ManualPurgeEnabled.</summary>
public class RetentionModel(AppDbContext db, RetentionService retention, IOptions<RetentionOptions> options) : PageModel
{
    public const int Limit = 500;
    public RetentionOptions Options => options.Value;

    [BindProperty(SupportsGet = true)] public string? Stav { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public bool Confirm { get; set; }

    public IReadOnlyList<RetentionRow> Rows { get; private set; } = [];
    public int Candidates { get; private set; }
    public int Held { get; private set; }
    public int Purged { get; private set; }
    /// <summary>Kandidáti výmazu podle platného druhu přestupku – admin vidí jen počty, ne obsah.</summary>
    public Dictionary<OffenseKind, int> CandidatesByKind { get; private set; } = [];
    public int EligibleUpTo => retention.EligibleUpToYear();
    public bool FromStartOfShredYear => string.Equals(options.Value.EligibleFrom, "StartOfShredYear", StringComparison.OrdinalIgnoreCase);

    public async Task OnGetAsync()
    {
        Candidates = await retention.Candidates().CountAsync();
        CandidatesByKind = (await retention.Candidates().Select(Case.OffenseKindEffective).GroupBy(k => k)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync()).ToDictionary(x => x.Key, x => x.Count);
        Held = await db.Cases.CountAsync(c => c.RetentionHold && c.PurgedAt == null && c.Status != CaseStatus.Draft);
        Purged = await db.Cases.CountAsync(c => c.PurgedAt != null);

        var q = Stav switch
        {
            "kandidati" => retention.Candidates(),
            "pozastavene" => db.Cases.Where(c => c.RetentionHold && c.PurgedAt == null && c.Status != CaseStatus.Draft),
            "vymazane" => db.Cases.Where(c => c.PurgedAt != null),
            _ => db.Cases.Where(c => c.Status != CaseStatus.Draft && c.PurgedAt == null),
        };
        var rows = await q.OrderBy(Case.ShredYearEffective).ThenBy(c => c.Handover!.SubmittedAt).Take(Limit)
            .Select(c => new
            {
                c.Id, Number = c.Handover != null ? c.Handover.Number : null, c.CaseNumber, PcrYear = c.ShredYear,
                Override = c.MmchInfo != null ? c.MmchInfo.ShredYearOverride : null, c.Status, c.RetentionHold,
                c.RetentionHoldReason, c.PurgedAt,
                Bytes = c.Attachments.Where(a => a.Status == AttachmentStatus.Complete).Sum(a => (long?)a.SizeBytes) ?? 0,
                Files = c.Attachments.Count(a => a.Status == AttachmentStatus.Complete),
            }).AsNoTracking().ToListAsync();
        Rows = rows.Select(r => new RetentionRow(r.Id, r.Number, r.CaseNumber, r.Override ?? r.PcrYear, r.Status, r.RetentionHold, r.RetentionHoldReason,
            r.PurgedAt, r.Bytes, r.Files,
            retention.StateOf(new Case
            {
                Status = r.Status, ShredYear = r.PcrYear, RetentionHold = r.RetentionHold, PurgedAt = r.PurgedAt,
                MmchInfo = r.Override is null ? null : new MmchCaseInfo { ShredYearOverride = r.Override },
            }),
            r.Override is null ? null : r.PcrYear)).ToList();
    }

    public async Task<IActionResult> OnPostHoldAsync(Guid id)
    {
        TempData["Message"] = await retention.SetHoldAsync(id, true, Reason)
            ? "Skartace případu byla pozastavena."
            : $"Skartaci nelze pozastavit – vyplňte důvod (nejvýše {RetentionService.HoldReasonMax} znaků); případ musí být odeslaný a nevymazaný.";
        return RedirectToPage(new { stav = Stav });
    }

    public async Task<IActionResult> OnPostReleaseAsync(Guid id)
    {
        TempData["Message"] = await retention.SetHoldAsync(id, false, null) ? "Pozastavení skartace bylo zrušeno." : "Pozastavení nelze zrušit.";
        return RedirectToPage(new { stav = Stav });
    }

    public async Task<IActionResult> OnPostPurgeAsync(Guid id)
    {
        if (!Confirm)
        {
            TempData["Message"] = "Výmaz nebyl proveden – potvrďte ho zaškrtnutím.";
            return RedirectToPage(new { stav = Stav });
        }
        var r = await retention.PurgeManuallyAsync(User, id);
        TempData["Message"] = r switch
        {
            PurgeResult.Purged => "Soubory a osobní údaje případu byly vymazány. Technický záznam o předání a audit zůstávají.",
            PurgeResult.Disabled => "Ruční výmaz je vypnutý. Zapnout ho může správce serveru v konfiguraci aplikace až po schválení pravidla výmazu.",
            PurgeResult.NotEligible => "Případ není kandidátem výmazu (pozastaven, rok skartace nenastal nebo už je vymazán).",
            _ => "Případ nebyl nalezen.",
        };
        return RedirectToPage(new { stav = Stav });
    }

    public static (string Text, string Css) StateTag(RetentionState s) => s switch
    {
        RetentionState.Candidate => ("Kandidát výmazu", "amber"),
        RetentionState.Held => ("Skartace pozastavena", "blue"),
        RetentionState.Purged => ("Vymazáno", "red"),
        RetentionState.NotYet => ("Lhůta neuplynula", "gray"),
        _ => ("Neodesláno", "gray"),
    };
}
