using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Web.Pages.Admin;

/// <summary>Stav fronty e-mailových avíz (outbox): počty, poslední zprávy, ruční opakování selhaných.</summary>
public class OutboxModel(AppDbContext db, OutboxService outbox, IOptions<SmtpOptions> smtp, IOptions<NotificationOptions> notifications) : PageModel
{
    public const int Limit = 100;

    [BindProperty(SupportsGet = true)] public string? Stav { get; set; }
    public IReadOnlyList<OutboxEmail> Mails { get; private set; } = [];
    public Dictionary<OutboxStatus, int> Counts { get; private set; } = [];
    public string Mode => smtp.Value.Mode;
    public bool DeliveryEnabled => outbox.DeliveryEnabled;
    public string[] Recipients => outbox.Recipients();
    public string[] TrafficRecipients => outbox.RecipientsFor(Domain.OffenseKind.Traffic);
    public string[] GeneralRecipients => outbox.RecipientsFor(Domain.OffenseKind.General);
    public string? PublicBaseUrl => notifications.Value.PublicBaseUrl;
    public int MaxAttempts => notifications.Value.MaxAttempts;

    public async Task OnGetAsync()
    {
        Counts = await db.OutboxEmails.GroupBy(m => m.Status).Select(g => new { g.Key, C = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.C);
        var q = db.OutboxEmails.AsNoTracking();
        q = Stav switch
        {
            "ceka" => q.Where(m => m.Status == OutboxStatus.Pending),
            "odeslano" => q.Where(m => m.Status == OutboxStatus.Sent),
            "selhalo" => q.Where(m => m.Status == OutboxStatus.Failed),
            _ => q,
        };
        Mails = await q.OrderByDescending(m => m.CreatedAt).Take(Limit).ToListAsync();
    }

    public async Task<IActionResult> OnPostRetryAsync(Guid id)
    {
        TempData["Message"] = await outbox.RetryAsync(id)
            ? "Avízo bylo znovu zařazeno k odeslání."
            : "Avízo nelze znovu zařadit (není ve stavu selhalo nebo nejsou nastaveni příjemci).";
        return RedirectToPage(new { stav = Stav });
    }

    /// <summary>Srozumitelný popis režimu doručování (technický název volby patří jen do dokumentace).</summary>
    public static string ModeLabel(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "smtp" => "Poštovní (SMTP) server",
        "pickup" => "Ukládání do souborů (vývoj)",
        _ => "Vypnuto",
    };

    public static (string Text, string Css) StatusTag(OutboxStatus s) => s switch
    {
        OutboxStatus.Pending => ("Čeká na odeslání", "amber"),
        OutboxStatus.Sent => ("Odesláno", "green"),
        _ => ("Selhalo", "red"),
    };
}
