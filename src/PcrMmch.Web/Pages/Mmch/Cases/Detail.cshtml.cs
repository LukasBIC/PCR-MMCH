using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Pages.Mmch.Cases;

/// <summary>
/// Detail přijatého případu pro MMCH: údaje PČR (jen ke čtení), videozáznamy, historie (včetně starších potvrzení
/// o převzetí ke stažení), potvrzení převzetí a interní evidence MMCH. Sem vede odkaz z e-mailového avíza.
/// </summary>
public class DetailModel(AppDbContext db, CaseAccessService access, AuditService audit, MmchCaseService mmch,
    SubmissionService submission, Services.Mail.FilingService filing) : PageModel
{
    /// <summary>Odeslání protokolu do podatelny (0.13.0); null = neodesílalo se (odesílání bylo vypnuté).</summary>
    public Services.Mail.FilingStatus? Filing { get; private set; }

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
        ("predani", "Založení, předání a převzetí"), ("druh", "Druh přestupku"), ("skartace", "Datum skartace"), ("evidence", "Interní evidence"),
    ];

    /// <summary>
    /// Položka historie případu (nejnovější první; „čeká na převzetí“ bez času nahoře). <paramref name="Url"/> = odkaz
    /// ke stažení dokumentu (starší potvrzení o převzetí).
    /// </summary>
    public record HistoryItem(string Kind, DateTimeOffset? At, string Title, string Sub, string? Url = null, string? UrlText = null);
    public bool HistoryShowAll => Historie == "vse";
    public int HistoryTotal { get; private set; }

    [BindProperty, StringLength(MmchCaseService.EspisMaxLength, ErrorMessage = "Číslo eSPIS může mít nejvýše {1} znaků.")]
    [Display(Name = "Číslo spisu / ID v eSPIS")]
    public string? EspisNumber { get; set; }

    [BindProperty, StringLength(MmchCaseService.NoteMaxLength, ErrorMessage = "Poznámka může mít nejvýše {1} znaků.")]
    [Display(Name = "Interní poznámka")]
    public string? Note { get; set; }

    [BindProperty] public long InfoVersion { get; set; }

    /// <summary>Nové datum skartace (úprava MMCH, &lt;input type="date"&gt;). Datum v protokolu a pro PČR zůstává.</summary>
    [BindProperty] public DateOnly? NewShredDate { get; set; }
    /// <summary>Chyba formuláře data skartace (zvlášť, aby se nemíchala s interní evidencí).</summary>
    public string? ShredDateError { get; private set; }

    /// <summary>Historie změn skartace (data od 0.10.0, roky do 0.9.x; nejnovější první) se jmény pracovníků.</summary>
    public IReadOnlyList<(ShredYearChange Change, string? ByName)> ShredYearChanges { get; private set; } = [];

    /// <summary>Nový druh přestupku (zařazení „Neurčeno“ nebo oprava). Údaj PČR ve snímku zůstává.</summary>
    [BindProperty] public OffenseKind? NewOffenseKind { get; set; }
    [BindProperty] public string? OffenseKindReason { get; set; }
    public string? OffenseKindError { get; private set; }
    public IReadOnlyList<(OffenseKindChange Change, string? ByName)> OffenseKindChanges { get; private set; } = [];

    public Attachment? Playing => Prehrat is { } p ? Attachments.FirstOrDefault(a => a.Id == p && MmchFileEndpoints.IsPlayable(a)) : null;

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
            MmchResult.Ok => "Převzetí případu bylo potvrzeno.",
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

    /// <summary>
    /// Formulář „Rok skartace“ z verze 0.9.x otevřený v prohlížeči během nasazení: nic nemění, jen vrátí na detail
    /// s výzvou zadat datum (jinak by neznámý handler skončil chybou 500).
    /// </summary>
    public IActionResult OnPostShredYear(Guid id)
    {
        TempData["Message"] = "Formulář byl zastaralý – rok skartace se už nemění. Zvolte nové datum skartace v kalendáři.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostShredDateAsync(Guid id)
    {
        // Neplatné datum: chyba bindingu → srozumitelná hláška místo technické.
        var invalid = ModelState.TryGetValue(nameof(NewShredDate), out var st) && st.Errors.Count > 0;
        ModelState.Remove(nameof(NewShredDate));
        var (r, error) = invalid
            ? (MmchResult.Invalid, "Zadejte platné datum skartace.")
            : await mmch.ChangeShredDateAsync(User, id, NewShredDate, InfoVersion);
        switch (r)
        {
            case MmchResult.NotFound:
                return NotFound();
            case MmchResult.Ok:
                TempData["Message"] = $"Datum skartace bylo změněno na {Infrastructure.AppTime.FormatDate(NewShredDate)}.";
                return RedirectToPage(new { id });
            case MmchResult.AlreadyDone:
                TempData["Message"] = "Datum skartace se nezměnilo (zadané datum už platí).";
                return RedirectToPage(new { id });
            case MmchResult.Conflict:
                ShredDateError = "Interní evidenci mezitím změnil jiný pracovník. Zkontrolujte aktuální datum skartace a změnu zopakujte.";
                break;
            default:
                ShredDateError = error ?? "Datum skartace nelze změnit.";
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

    /// <summary>
    /// Stažení potvrzení o převzetí vytvořeného do verze 0.9.x (nová se negenerují; kontrolovaný endpoint, ověření SHA-256, audit).
    /// </summary>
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
        Filing = await filing.StatusForCaseAsync(c.Id);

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
            all.Add(ch.NewDate is { } nd
                ? new("skartace", ch.ChangedAt, $"Datum skartace změněno z {Infrastructure.AppTime.FormatDate(ch.OldDate)} na {Infrastructure.AppTime.FormatDate(nd)}",
                    $"{Infrastructure.AppTime.Format(ch.ChangedAt)} · {by}")
                : new("skartace", ch.ChangedAt, $"Rok skartace změněn z {ch.OldYear} na {ch.NewYear}",
                    $"{Infrastructure.AppTime.Format(ch.ChangedAt)} · {by}{(ch.Reason is null ? "" : " · důvod: " + ch.Reason)}"));
        if (c.MmchInfo is { } info)
            all.Add(new("evidence", info.UpdatedAt, $"Interní evidence {b.RecipientShort} naposledy upravena",
                $"{Infrastructure.AppTime.Format(info.UpdatedAt)} · {InfoUpdatedByName}"));
        if (h?.ReceiptStorageKey is not null && c.PurgedAt is null)
            all.Add(new("predani", h.ReceiptCreatedAt ?? c.ReceivedAt, "Potvrzení o převzetí (PDF)",
                $"{Infrastructure.AppTime.Format(h.ReceiptCreatedAt ?? c.ReceivedAt)} · vytvořeno při převzetí (do verze 0.9)",
                $"/Mmch/Cases/{c.Id}?handler=Receipt", "Stáhnout PDF"));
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
