using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>
/// Nastavení měnitelná za běhu (0.13.0): odesílání PDF protokolů do podatelny (přepínač, adresa) a testovací e-mail.
/// Ukládá se v DB (app_settings), každá změna do auditu.
/// </summary>
public class SettingsModel(FilingService filing, OutboxService outbox, IOptions<SmtpOptions> smtp) : PageModel
{
    public FilingSettings Current { get; private set; } = null!;
    public IReadOnlyList<OutboxEmail> Recent { get; private set; } = [];
    public bool DeliveryEnabled => outbox.DeliveryEnabled;
    public SmtpOptions Smtp => smtp.Value;
    public FilingOptions Options => filing.Options;

    [BindProperty] public bool FilingEnabled { get; set; }
    [BindProperty] public string? FilingAddress { get; set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        FilingEnabled = Current.Enabled;
        FilingAddress = Current.Address;
    }

    private async Task LoadAsync()
    {
        Current = await filing.GetAsync();
        Recent = await filing.RecentAsync();
    }

    public async Task<IActionResult> OnPostFilingAsync()
    {
        var res = await filing.UpdateAsync(FilingEnabled, FilingAddress, CaseAccessService.UserId(User));
        if (!res.Ok)
        {
            Error = res.Error;
            await LoadAsync();
            return Page();
        }
        TempData["Message"] = !res.Changed ? "Nastavení podatelny je beze změny."
            : FilingEnabled ? "Uloženo. Protokoly nově odeslaných případů se budou posílat do podatelny."
            : "Uloženo. Odesílání protokolů do podatelny je vypnuté.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestAsync()
    {
        var res = await filing.EnqueueTestAsync();
        TempData["Message"] = res.Ok
            ? $"Testovací e-mail byl zařazen do fronty na adresu {(await filing.GetAsync()).Address}. Výsledek uvidíte níže (obnovte stránku) a v auditu."
            : res.Error;
        return RedirectToPage();
    }
}
