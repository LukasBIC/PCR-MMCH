using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Pages.Mmch.Cases;

/// <summary>
/// Detail přijatého případu pro MMCH: údaje PČR (jen ke čtení), videozáznamy, historie,
/// potvrzení převzetí a interní evidence MMCH. Sem vede odkaz z e-mailového avíza.
/// </summary>
public class DetailModel(AppDbContext db, CaseAccessService access, AuditService audit, MmchCaseService mmch,
    SubmissionService submission) : PageModel
{
    public Case Case { get; private set; } = null!;
    public IReadOnlyList<Attachment> Attachments { get; private set; } = [];
    public string? ReceivedByName { get; private set; }
    public string? InfoUpdatedByName { get; private set; }
    public string? CreatedByName { get; private set; }
    public bool FilesAvailable => CaseAccessService.MmchCanAccessFiles(Case);

    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? Prehrat { get; set; }
    /// <summary>Historie: „vse“ = úplný seznam (jinak nejnovějších <see cref="Infrastructure.ListPreview.Count"/>).</summary>
    [BindProperty(SupportsGet = true)] public string? Historie { get; set; }
    /// <summary>Filtr úplné historie podle typu (<see cref="HistoryKinds"/>), prázdné = vše.</summary>
    [BindProperty(SupportsGet = true)] public string? Typ { get; set; }

    public static readonly (string Key, string Label)[] HistoryKinds =
    [
        ("predani", "Založení, předání a převzetí"), ("druh", "Druh přestupku"), ("skartace", "Rok skartace"), ("evidence", "Interní evidence"),
    ];

    /// <summary>Položka historie případu (nejnovější první; „čeká na převzetí“ bez času nahoře).</summary>
    public record HistoryItem(string Kind, DateTimeOffset? At, string Title, string Sub);
    public bool HistoryShowAll => Historie == "vse";
    public int HistoryTotal { get; private set; }

    [BindProperty, StringLength(MmchCaseService.EspisMaxLength, ErrorMessage = "Číslo eSPIS může mít nejvýše {1} znaků.")]
    [Display(Name = "Číslo spisu / ID v eSPIS")]
    public string? EspisNumber { get; set; }

    [BindProperty, StringLength(MmchCaseService.NoteMaxLength, ErrorMessage = "Poznámka může mít nejvýše {1} znaků.")]
    [Display(Name = "Interní poznámka")]
    public string? Note { get; set; }

    [BindProperty] public long InfoVersion { get; set; }

    /// <summary>Nový rok skartace (úprava MMCH). Původní rok PČR zůstává v údajích PČR i ve snímku předání.</summary>
    [BindProperty] public int? NewShredYear { get; set; }
    [BindProperty] public string? ShredYearReason { get; set; }
    /// <summary>Chyba formuláře roku skartace (zvlášť, aby se nemíchala s interní evidencí).</summary>
    public string? ShredYearError { get; private set; }

    /// <summary>Historie změn roku skartace (nejnovější první) se jmény pracovníků.</summary>
    public IReadOnlyList<(ShredYearChange Change, string? ByName)> ShredYearChanges { get; private set; } = [];

    /// <summary>Nový druh přestupku (zařazení „Neurčeno“ nebo oprava). Údaj PČR ve snímku zůstává.</summary>
    [BindProperty] public OffenseKind? NewOffenseKind { get; set; }
    [BindProperty] public string? OffenseKindReason { get; set; }
    public string? OffenseKindError { get; private set; }
    public IReadOnlyList<(OffenseKindChange Change, string? ByName)> OffenseKindChanges { get; private set; } = [];

    public Attachment? Playing => Prehrat is { } p ? Attachments.FirstOrDefault(a => a.Id == p) : null;

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id) is { } stop) return stop;
        EspisNumber = Case.MmchInfo?.EspisNumber;
        Note = Case.MmchInfo?.Note;
        await audit.WriteAsync(AuditService.Actions.CaseViewed, caseId: id, target: Case.Handover?.Number);
        return Page();
    }

    [BindProperty] public string? ReceiveEspis { get; set; }

    public async Task<IActionResult> OnPostReceiveAsync(Guid id)
    {
        var r = await mmch.ReceiveAsync(User, id, ReceiveEspis);
        if (r == MmchResult.NotFound) return NotFound();
        TempData["Message"] = r switch
        {
            MmchResult.Ok => "Převzetí případu bylo potvrzeno, potvrzení o převzetí (PDF) je ke stažení.",
            MmchResult.Invalid => $"Číslo eSPIS může mít nejvýše {MmchCaseService.EspisMaxLength} znaků.",
            _ => "Případ už byl převzat.",
        };
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostInfoAsync(Guid id)
    {
        if (ModelState.IsValid)
        {
            var r = await mmch.SaveInfoAsync(User, id, EspisNumber, Note, InfoVersion);
            switch (r)
            {
                case MmchResult.NotFound:
                    return NotFound();
                case MmchResult.Ok or MmchResult.AlreadyDone:
                    TempData["Message"] = r == MmchResult.Ok ? "Interní údaje byly uloženy." : "Interní údaje se nezměnily.";
                    return RedirectToPage(new { id });
                case MmchResult.Conflict:
                    ModelState.AddModelError("", "Interní údaje mezitím změnil jiný pracovník. Zkontrolujte aktuální stav a změnu zopakujte.");
                    break;
                default:
                    ModelState.AddModelError("", "Interní údaje nelze uložit (neplatné hodnoty nebo skartovaný případ).");
                    break;
            }
        }
        if (await LoadAsync(id) is { } stop) return stop;
        if (ModelState.ErrorCount > 0 && !ModelState.ContainsKey(nameof(EspisNumber)))
        {
            // Konflikt: zobrazit aktuální verzi, kterou uživatel přepíše až vědomě.
            InfoVersion = Case.MmchInfo?.UpdatedAt.UtcTicks ?? 0;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostShredYearAsync(Guid id)
    {
        // Nečíselný vstup: chyba bindingu → srozumitelná hláška místo technické.
        var notNumber = ModelState.TryGetValue(nameof(NewShredYear), out var st) && st.Errors.Count > 0;
        ModelState.Remove(nameof(NewShredYear));
        var (r, error) = notNumber
            ? (MmchResult.Invalid, "Rok skartace musí být celé číslo, např. 2040.")
            : await mmch.ChangeShredYearAsync(User, id, NewShredYear, ShredYearReason, InfoVersion);
        switch (r)
        {
            case MmchResult.NotFound:
                return NotFound();
            case MmchResult.Ok:
                TempData["Message"] = $"Rok skartace byl změněn na {NewShredYear}.";
                return RedirectToPage(new { id });
            case MmchResult.AlreadyDone:
                TempData["Message"] = "Rok skartace se nezměnil (zadaný rok už platí).";
                return RedirectToPage(new { id });
            case MmchResult.Conflict:
                ShredYearError = "Interní evidenci mezitím změnil jiný pracovník. Zkontrolujte aktuální rok skartace a změnu zopakujte.";
                break;
            default:
                ShredYearError = error ?? "Rok skartace nelze změnit.";
                break;
        }
        if (await LoadAsync(id) is { } stop) return stop;
        EspisNumber = Case.MmchInfo?.EspisNumber;
        Note = Case.MmchInfo?.Note;
        return Page();
    }

    public async Task<IActionResult> OnPostOffenseKindAsync(Guid id)
    {
        ModelState.Remove(nameof(NewOffenseKind));
        var (r, error) = await mmch.ChangeOffenseKindAsync(User, id, NewOffenseKind, OffenseKindReason, InfoVersion);
        switch (r)
        {
            case MmchResult.NotFound:
                return NotFound();
            case MmchResult.Ok:
                var label = Infrastructure.CaseDisplay.KindLabel(NewOffenseKind!.Value);
                // Po přeřazení do skupiny, ve které uživatel není, případ přestane vidět.
                if (await access.FindForMmchAsync(User, id) is null)
                {
                    TempData["Message"] = $"Případ byl zařazen jako „{label}“ a předán příslušné skupině – mezi vašimi případy už není.";
                    return Redirect(Infrastructure.Navigation.MmchCases);
                }
                TempData["Message"] = $"Druh přestupku byl nastaven na „{label}“.";
                return RedirectToPage(new { id });
            case MmchResult.AlreadyDone:
                TempData["Message"] = "Druh přestupku se nezměnil.";
                return RedirectToPage(new { id });
            case MmchResult.Conflict:
                OffenseKindError = "Interní evidenci mezitím změnil jiný pracovník. Zkontrolujte aktuální druh a změnu zopakujte.";
                break;
            default:
                OffenseKindError = error ?? "Druh přestupku nelze změnit.";
                break;
        }
        if (await LoadAsync(id) is { } stop) return stop;
        EspisNumber = Case.MmchInfo?.EspisNumber;
        Note = Case.MmchInfo?.Note;
        return Page();
    }

    /// <summary>Stažení PDF protokolu (kontrolovaný endpoint, ověření SHA-256, audit).</summary>
    public async Task<IActionResult> OnGetProtocolAsync(Guid id)
    {
        if (await LoadAsync(id) is { } stop) return stop;
        if (Case.Handover is not { } h || Case.PurgedAt is not null)
            return NotFound();
        var path = await submission.VerifiedProtocolPathAsync(h);
        if (path is null)
            return StatusCode(StatusCodes.Status500InternalServerError);
        await audit.WriteAsync(AuditService.Actions.ProtocolDownloaded, caseId: id, target: h.Number);
        return PhysicalFile(path, "application/pdf", $"Predavaci-protokol-{h.Number}.pdf");
    }

    /// <summary>Stažení potvrzení o převzetí (kontrolovaný endpoint, ověření SHA-256, audit).</summary>
    public async Task<IActionResult> OnGetReceiptAsync(Guid id)
    {
        if (await LoadAsync(id) is { } stop) return stop;
        if (Case.Handover is not { } h || Case.PurgedAt is not null || h.ReceiptStorageKey is null)
            return NotFound();
        var path = await submission.VerifiedReceiptPathAsync(h);
        if (path is null)
            return StatusCode(StatusCodes.Status500InternalServerError);
        await audit.WriteAsync(AuditService.Actions.ReceiptDownloaded, caseId: id, target: h.Number);
        return PhysicalFile(path, "application/pdf", $"Potvrzeni-o-prevzeti-{h.Number}.pdf");
    }

    private async Task<IActionResult?> LoadAsync(Guid id)
    {
        var c = await access.FindForMmchAsync(User, id, includeDetails: true);
        if (c is null)
        {
            await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: id, target: Request.Path.Value, success: false);
            return NotFound();
        }
        Case = c;
        Attachments = c.Attachments.Where(a => a.Status == AttachmentStatus.Complete).OrderBy(a => a.CreatedAt).ToList();
        InfoVersion = c.MmchInfo?.UpdatedAt.UtcTicks ?? 0;
        var ids = new[] { c.ReceivedById, c.MmchInfo?.UpdatedById, c.CreatedById }.Where(x => x is not null).Select(x => x!.Value).ToList();
        var names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName);
        ReceivedByName = c.ReceivedById is { } r ? names.GetValueOrDefault(r) : null;
        InfoUpdatedByName = c.MmchInfo is { } i ? names.GetValueOrDefault(i.UpdatedById) : null;
        CreatedByName = names.GetValueOrDefault(c.CreatedById);

        var changes = await db.ShredYearChanges.AsNoTracking().Where(x => x.CaseId == c.Id).OrderByDescending(x => x.Id).ToListAsync();
        var kindChanges = await db.OffenseKindChanges.AsNoTracking().Where(x => x.CaseId == c.Id).OrderByDescending(x => x.Id).ToListAsync();
        var changers = changes.Select(x => x.ChangedById).Concat(kindChanges.Select(x => x.ChangedById)).Distinct().ToList();
        var changerNames = await db.Users.Where(u => changers.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName);
        ShredYearChanges = changes.Select(x => (x, changerNames.GetValueOrDefault(x.ChangedById))).ToList();
        OffenseKindChanges = kindChanges.Select(x => (x, changerNames.GetValueOrDefault(x.ChangedById))).ToList();
        return null;
    }

    /// <summary>Historie případu: náhled nejnovějších položek, nebo úplný seznam s filtrem podle typu.</summary>
    public IReadOnlyList<HistoryItem> History(Infrastructure.BrandingOptions b)
    {
        var c = Case;
        var h = c.Handover;
        var all = new List<HistoryItem>();
        foreach (var (ch, by) in OffenseKindChanges)
            all.Add(new("druh", ch.ChangedAt, $"Druh přestupku: {Infrastructure.CaseDisplay.KindLabel(ch.OldKind)} → {Infrastructure.CaseDisplay.KindLabel(ch.NewKind)}",
                $"{Infrastructure.AppTime.Format(ch.ChangedAt)} · {by}{(ch.Reason is null ? "" : " · důvod: " + ch.Reason)}"));
        foreach (var (ch, by) in ShredYearChanges)
            all.Add(new("skartace", ch.ChangedAt, $"Rok skartace změněn z {ch.OldYear} na {ch.NewYear}",
                $"{Infrastructure.AppTime.Format(ch.ChangedAt)} · {by} · důvod: {ch.Reason}"));
        if (c.MmchInfo is { } info)
            all.Add(new("evidence", info.UpdatedAt, $"Interní evidence {b.RecipientShort} naposledy upravena",
                $"{Infrastructure.AppTime.Format(info.UpdatedAt)} · {InfoUpdatedByName}"));
        all.Add(c.ReceivedAt is null
            ? new("predani", null, "Čeká na převzetí", "Čeká na potvrzení převzetí")
            : new("predani", c.ReceivedAt, $"Převzato pracovníkem {b.RecipientShort}", $"{Infrastructure.AppTime.Format(c.ReceivedAt)} · {ReceivedByName}"));
        all.Add(new("predani", h?.SubmittedAt, $"Elektronické předání a vytvoření protokolu {h?.Number}",
            $"{Infrastructure.AppTime.Format(h?.SubmittedAt)} · {h?.SubmittedByName}"));
        all.Add(new("predani", c.CreatedAt, $"Založení případu na {b.SenderShort}", Infrastructure.AppTime.Format(c.CreatedAt)));

        var ordered = all.OrderByDescending(x => x.At ?? DateTimeOffset.MaxValue).ToList();
        HistoryTotal = ordered.Count;
        if (!HistoryShowAll)
            return ordered.Take(Infrastructure.ListPreview.Count).ToList();
        return HistoryKinds.Any(k => k.Key == Typ) ? ordered.Where(x => x.Kind == Typ).ToList() : ordered;
    }
}
