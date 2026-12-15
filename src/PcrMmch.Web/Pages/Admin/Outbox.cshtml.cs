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
    /// <summary>Velikost stránky úplného seznamu (?vse=true); bez něj náhled <see cref="ListPreview.Count"/> nejnovějších.</summary>
    public const int PageSize = 50;

    [BindProperty(SupportsGet = true)] public string? Stav { get; set; }
    [BindProperty(SupportsGet = true)] public bool Vse { get; set; }
    [BindProperty(SupportsGet = true)] public int Strana { get; set; } = 1;
    public int Matching { get; private set; }
    public int Pages => Math.Max(1, (Matching + PageSize - 1) / PageSize);

    public string ListUrl(bool all, int page = 1) => Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/Admin/Outbox",
        new Dictionary<string, string?> { ["stav"] = Stav, ["vse"] = all ? "true" : null, ["strana"] = all && page > 1 ? page.ToString() : null }
            .Where(x => !string.IsNullOrEmpty(x.Value))!);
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
        Matching = await q.CountAsync();
        Strana = Math.Clamp(Strana, 1, Pages);
        var ordered = q.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id);
        Mails = Vse
            ? await ordered.Skip((Strana - 1) * PageSize).Take(PageSize).ToListAsync()
            : await ordered.Take(ListPreview.Count).ToListAsync();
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
