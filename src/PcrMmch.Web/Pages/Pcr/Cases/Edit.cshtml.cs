using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Krok 1 průvodce – úprava rozpracovaného případu, případně jeho smazání.</summary>
public class EditModel(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time)
    : PcrCasePageModel(db, access, audit, time)
{
    [BindProperty] public CaseInput Input { get; set; } = new();
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        Input = CaseInput.From(Case, Version);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        foreach (var (key, err) in Input.ValidateOffenders(Infrastructure.AppTime.Today(Time)))
            ModelState.AddModelError(key, err);
        if (!ModelState.IsValid)
            return Page();

        if (Input.Version != Version)
        {
            Error = ConflictMessage;
            return Page();
        }

        var changed = Input.ApplyTo(Case);
        if (changed.Count > 0)
        {
            ExpectVersion(Input.Version);
            Case.UpdatedAt = Time.GetUtcNow();
            Audit.Add(AuditService.Actions.CaseUpdated, caseId: Case.Id, target: Case.CaseNumber,
                detail: "změněno: " + string.Join(", ", changed));
            try
            {
                await Db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                Error = ConflictMessage;
                return Page();
            }
        }
        return RedirectToPage("/Pcr/Cases/Videos", new { id });
    }

    /// <summary>„Přidat dalšího přestupce“ – nic neukládá (uloží až „Uložit a pokračovat“).</summary>
    public async Task<IActionResult> OnPostAddOffenderAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        OffenderRows.Add(Input);
        ModelState.Clear();
        return Page();
    }

    /// <summary>„Odebrat“ u řádku přestupce – nic neukládá; alespoň jeden řádek zůstává.</summary>
    public async Task<IActionResult> OnPostRemoveOffenderAsync(Guid id, int index)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        OffenderRows.Remove(Input, index);
        ModelState.Clear();
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id)
    {
        if (await LoadAsync(id, requireEditable: true, includeAttachments: true) is { } stop) return stop;
        if (!CanDelete)
        {
            Input = CaseInput.From(Case, Version);
            Error = "Rozpracovaný případ může smazat jen ten, kdo ho založil.";
            return Page();
        }
        if (Case.Attachments.Count > 0)
        {
            Input = CaseInput.From(Case, Version);
            Error = "Případ má přiložené videozáznamy. Před smazáním je odeberte.";
            return Page();
        }
        if (Input.Version != Version)
        {
            Input = CaseInput.From(Case, Version);
            Error = ConflictMessage;
            return Page();
        }

        ExpectVersion(Input.Version);
        Db.Cases.Remove(Case);
        Audit.Add(AuditService.Actions.CaseDeleted, caseId: Case.Id, target: Case.CaseNumber);
        try
        {
            await Db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            Db.ChangeTracker.Clear();
            Error = ConflictMessage;
            return Page();
        }
        TempData["Message"] = $"Rozpracovaný případ {Case.CaseNumber} byl smazán.";
        return RedirectToPage("/Pcr/Cases/Index");
    }
}
