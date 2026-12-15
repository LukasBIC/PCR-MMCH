using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Services.Mail;

/// <summary>
/// Trvalá fronta e-mailů (tabulka outbox_emails). Zpráva se zakládá ve stejné transakci jako předání,
/// doručuje ji <see cref="OutboxWorker"/> s opakováním. Výpadek SMTP tak předání neblokuje ani neztratí.
/// </summary>
public class OutboxService(AppDbContext db, IMailTransport transport, IOptions<NotificationOptions> notifications,
    IOptions<SmtpOptions> smtp, IOptions<BrandingOptions> branding, TimeProvider time, ILogger<OutboxService> log,
    AuditService audit, OutboxSignal signal)
{
    public bool DeliveryEnabled => transport.Enabled;

    /// <summary>
    /// Ruční nové zařazení selhaného avíza (administrace). Avízo bez příjemců dostane aktuálně nastavené příjemce.
    /// </summary>
    public async Task<bool> RetryAsync(Guid id)
    {
        var mail = await db.OutboxEmails.FirstOrDefaultAsync(m => m.Id == id && m.Status == OutboxStatus.Failed);
        if (mail is null) return false;
        if (string.IsNullOrWhiteSpace(mail.To))
        {
            string[] recipients;
            if (mail.Kind == OutboxKind.Security)
                recipients = SecurityRecipients();
            else
            {
                // Avízo k předání: příjemci podle aktuálního (platného) druhu případu.
                var kind = mail.CaseId is { } cid
                    ? await db.Cases.Where(c => c.Id == cid).Select(Case.OffenseKindEffective).FirstOrDefaultAsync()
                    : OffenseKind.Unspecified;
                recipients = RecipientsFor(kind);
            }
            if (recipients.Length == 0) return false;
            mail.To = string.Join(", ", recipients);
        }
        mail.Status = OutboxStatus.Pending;
        mail.Attempts = 0;
        mail.NextAttemptAt = time.GetUtcNow();
        mail.LastError = null;
        audit.Add(AuditService.Actions.OutboxRetried, caseId: mail.CaseId, target: $"outbox:{mail.Id}");
        await db.SaveChangesAsync();
        signal.Notify();
        return true;
    }

    /// <summary>Jedna položka může obsahovat víc adres oddělených čárkou nebo středníkem (pohodlné v .env).</summary>
    public string[] Recipients() => Split(notifications.Value.Recipients);

    /// <summary>
    /// Příjemci avíza podle druhu přestupku: dopravní / obecné, bez nastavení společní příjemci (Recipients).
    /// Neurčeno = příjemci obou skupin.
    /// </summary>
    public string[] RecipientsFor(OffenseKind kind)
    {
        var n = notifications.Value;
        string[] Of(string[] specific) => Split(specific) is { Length: > 0 } s ? s : Recipients();
        return kind switch
        {
            OffenseKind.Traffic => Of(n.TrafficRecipients),
            OffenseKind.General => Of(n.GeneralRecipients),
            _ => Of(n.TrafficRecipients).Concat(Of(n.GeneralRecipients)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
        };
    }

    /// <summary>Příjemci bezpečnostních avíz (Notifications:SecurityRecipients).</summary>
    public string[] SecurityRecipients() => Split(notifications.Value.SecurityRecipients);

    private static string[] Split(IEnumerable<string?> items) => items
        .SelectMany(r => (r ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Akce, o kterých jde bezpečnostní avízo (a které ukazuje přehled administrátora).</summary>
    public static readonly string[] SecurityActions =
    [
        AuditService.Actions.UserCreated, AuditService.Actions.AdminBootstrapped,
        AuditService.Actions.PasswordReset, AuditService.Actions.UserRoleChanged, AuditService.Actions.UserGroupsChanged,
    ];

    /// <summary>
    /// Bezpečnostní avízo o změně účtu (S1): kdo, komu, co a kdy. Nikdy heslo ani údaje o případech.
    /// Zakládá se v kontextu volajícího – uloží se spolu s auditní událostí.
    /// </summary>
    public OutboxEmail EnqueueSecurityNotice(string what, string account, string? detail, string actor, string source)
    {
        var b = branding.Value;
        var now = time.GetUtcNow();
        var detailLine = string.IsNullOrWhiteSpace(detail) ? "-" : detail;
        var body = $"""
            Dobrý den,

            v aplikaci {b.AppTitle} došlo k bezpečnostně významné změně uživatelského účtu.

            Akce: {what}
            Účet: {account}
            Podrobnosti: {detailLine}
            Provedl: {actor} (zdroj: {source})
            Čas: {AppTime.Format(now)}

            Pokud změnu neočekáváte, ověřte ji u správce aplikace a v auditním logu.
            Zpráva neobsahuje hesla ani údaje o případech. Byla vygenerována automaticky, neodpovídejte na ni.
            """;
        var recipients = SecurityRecipients();
        var mail = new OutboxEmail
        {
            Id = Guid.NewGuid(),
            Kind = OutboxKind.Security,
            CreatedAt = now,
            To = string.Join(", ", recipients),
            Subject = $"Bezpečnostní avízo: {what} – {account}",
            Body = body,
            Status = OutboxStatus.Pending,
            NextAttemptAt = now,
        };
        if (recipients.Length == 0)
        {
            mail.Status = OutboxStatus.Failed;
            mail.LastError = "Nejsou nastaveni příjemci upozornění na změny účtů.";
            log.LogWarning("Bezpečnostní avízo nelze doručit: nejsou nastaveni příjemci");
        }
        db.OutboxEmails.Add(mail);
        return mail;
    }

    public const int MaxErrorLength = 1000;

    /// <summary>
    /// Avízo o novém předání pro MMCH. Záměrně BEZ údajů o přestupci, ČJ, názvu i videa –
    /// jen číslo předání, čas, počet souborů a odkaz (CLAUDE.md bod 3).
    /// </summary>
    public OutboxEmail EnqueueHandoverNotice(HandoverSnapshot s)
    {
        var b = branding.Value;
        // Odkaz se do uloženého textu NEVKLÁDÁ: doplní se až při odeslání z aktuální veřejné adresy
        // (změna adresy aplikace se tak projeví i u avíz, která čekají nebo se posílají znovu).
        var link = LinkPlaceholder;
        var kind = s.Case.OffenseKind ?? OffenseKind.Unspecified;
        var body = $"""
            Dobrý den,

            v aplikaci {b.AppTitle} bylo přijato nové předání od organizace {b.SenderName}.

            Číslo předání: {s.HandoverNumber}
            Odesláno: {AppTime.Format(s.SubmittedAt)}
            Počet videozáznamů: {s.Attachments.Count}
            Druh přestupku: {CaseDisplay.KindLabel(kind)}

            {LinkLinePrefix}{link}

            Zpráva neobsahuje osobní údaje ani videozáznamy. Byla vygenerována automaticky, neodpovídejte na ni.
            """;
        var recipients = RecipientsFor(kind);
        var now = time.GetUtcNow();
        var mail = new OutboxEmail
        {
            Id = Guid.NewGuid(),
            CreatedAt = now,
            To = string.Join(", ", recipients),
            Subject = $"Nové předání videozáznamu {s.HandoverNumber}",
            Body = body,
            Status = OutboxStatus.Pending,
            NextAttemptAt = now,
            CaseId = s.Case.Id,
        };
        if (recipients.Length == 0)
        {
            // Předání se nesmí zablokovat – zpráva se uloží jako selhaná a je vidět v provozním přehledu.
            mail.Status = OutboxStatus.Failed;
            mail.LastError = "Nejsou nastaveni příjemci avíz o předání.";
            log.LogWarning("Avízo k předání {Number} nelze doručit: nejsou nastaveni příjemci", s.HandoverNumber);
        }
        db.OutboxEmails.Add(mail);
        return mail;
    }

    /// <summary>
    /// Týdenní souhrn případů ke skartaci (po termínu a do <paramref name="warnDays"/> dní) pro příjemce MMCH podle druhu.
    /// Jen čísla předání, druh, datum skartace a stav – bez údajů o případu a přestupci.
    /// </summary>
    public void EnqueueShredDigest(IReadOnlyList<Admin.ShredDigestItem> items, DateOnly today, int warnDays)
    {
        var baseUrl = notifications.Value.PublicBaseUrl;
        var link = string.IsNullOrWhiteSpace(baseUrl) ? "v aplikaci: Přehled → K výmazu" : $"{baseUrl.TrimEnd('/')}/Mmch/Skartace";
        var now = time.GetUtcNow();
        // Stejná sada příjemců = jedna zpráva (příjemci se mohou pro druhy překrývat).
        foreach (var group in items.GroupBy(i => string.Join(", ", RecipientsFor(i.Kind))))
        {
            var lines = group.Select(i =>
            {
                var state = i.Hold ? "skartace pozastavena"
                    : i.ShredDate <= today ? (i.Status == CaseStatus.Received ? "PO TERMÍNU – bude vymazáno při nejbližším běhu" : "PO TERMÍNU – nepřevzato, výmaz se neprovede")
                    : $"za {i.ShredDate.DayNumber - today.DayNumber} dní";
                return $"- {i.Number} · {CaseDisplay.KindLabel(i.Kind)} · datum skartace {AppTime.FormatDate(i.ShredDate)} · {state}";
            });
            var body = $"""
                Dobrý den,

                souhrn případů, u kterých nastal termín skartace nebo nastane do {warnDays} dní:

                {string.Join(Environment.NewLine, lines)}

                Po termínu systém případ automaticky vymaže (videa, protokol, potvrzení i evidenci). Výmaz zablokuje
                pozastavení skartace (požádejte administrátora) nebo dosud nepotvrzené převzetí.

                Přehled: {link}

                Zpráva neobsahuje osobní údaje. Byla vygenerována automaticky, neodpovídejte na ni.
                """;
            var mail = new OutboxEmail
            {
                Id = Guid.NewGuid(),
                Kind = OutboxKind.ShredDigest,
                CreatedAt = now,
                To = group.Key,
                Subject = $"Skartace – případy po termínu nebo do {warnDays} dní: {group.Count()}",
                Body = body,
                Status = OutboxStatus.Pending,
                NextAttemptAt = now,
            };
            if (group.Key.Length == 0)
            {
                mail.Status = OutboxStatus.Failed;
                mail.LastError = "Nejsou nastaveni příjemci avíz MMCH.";
            }
            db.OutboxEmails.Add(mail);
        }
        signal.Notify();
    }

    /// <summary>Začátek řádku s odkazem v avízu o předání; zbytek řádku se skládá při odeslání.</summary>
    public const string LinkLinePrefix = "Detail předání (po přihlášení): ";
    public const string LinkPlaceholder = "[odkaz doplní aplikace při odeslání]";

    private static readonly System.Text.RegularExpressions.Regex LinkLine = new(
        "^" + System.Text.RegularExpressions.Regex.Escape(LinkLinePrefix) + "[^\r\n]*",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Krátký odkaz pro QR kód v PDF: &lt;veřejná adresa&gt;/p/&lt;číslo předání&gt; (stránka /p přesměruje na detail podle
    /// role a oprávnění); null, když veřejná adresa není nastavená.
    /// </summary>
    public string? HandoverShortUrlOrNull(string handoverNumber)
    {
        var baseUrl = notifications.Value.PublicBaseUrl;
        return string.IsNullOrWhiteSpace(baseUrl) ? null : $"{baseUrl.TrimEnd('/')}/p/{handoverNumber}";
    }

    /// <summary>Odkaz na detail případu pro MMCH z aktuálně nastavené veřejné adresy.</summary>
    public string HandoverLink(Guid caseId)
    {
        var baseUrl = notifications.Value.PublicBaseUrl;
        return string.IsNullOrWhiteSpace(baseUrl)
            ? "Odkaz není nakonfigurován – přihlaste se do aplikace a otevřete přijaté případy."
            : $"{baseUrl.TrimEnd('/')}/Mmch/Cases/{caseId}";
    }

    /// <summary>
    /// Text avíza k odeslání: řádek s odkazem se nahradí odkazem z aktuální adresy. Platí i pro avíza
    /// uložená starší verzí, která odkaz obsahují přímo (např. policie.chomutov.cz).
    /// </summary>
    public string BodyForSending(OutboxEmail mail) =>
        mail.Kind == OutboxKind.Handover && mail.CaseId is { } caseId
            ? LinkLine.Replace(mail.Body, _ => LinkLinePrefix + HandoverLink(caseId), 1)
            : mail.Body;

    /// <summary>Zpracuje splatné zprávy. Vrací počet úspěšně odeslaných.</summary>
    public async Task<int> ProcessDueAsync(int batchSize = 20, CancellationToken ct = default)
    {
        if (!transport.Enabled)
            return 0;
        var sent = 0;
        var maxAttempts = notifications.Value.MaxAttempts;
        for (var i = 0; i < batchSize; i++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var now = time.GetUtcNow();
            // SKIP LOCKED: více současných zpracování (restart, ruční spuštění) nepošle zprávu dvakrát.
            var mail = await db.OutboxEmails
                .FromSql($"SELECT * FROM outbox_emails WHERE status = {(int)OutboxStatus.Pending} AND next_attempt_at <= {now} ORDER BY next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED")
                .FirstOrDefaultAsync(ct);
            if (mail is null)
                break;

            mail.Attempts++;
            try
            {
                await transport.SendAsync(BuildMessage(mail), ct);
                mail.Status = OutboxStatus.Sent;
                mail.SentAt = time.GetUtcNow();
                mail.LastError = null;
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var error = $"{ex.GetType().Name}: {ex.Message}";
                mail.LastError = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
                if (mail.Attempts >= maxAttempts)
                {
                    mail.Status = OutboxStatus.Failed;
                    log.LogError("Avízo {MailId} se nepodařilo doručit ani po {Attempts} pokusech: {Error}", mail.Id, mail.Attempts, mail.LastError);
                }
                else
                {
                    mail.NextAttemptAt = time.GetUtcNow() + Backoff(mail.Attempts);
                    log.LogWarning("Doručení avíza {MailId} selhalo (pokus {Attempts}), další pokus {Next:u}: {Error}",
                        mail.Id, mail.Attempts, mail.NextAttemptAt, mail.LastError);
                }
            }
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }
        return sent;
    }

    /// <summary>1, 2, 4, … minut, nejvýše 60 minut mezi pokusy.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Max(0, attempts - 1))));

    private MimeMessage BuildMessage(OutboxEmail mail)
    {
        var o = smtp.Value;
        var m = new MimeMessage();
        m.From.Add(new MailboxAddress(o.FromName, o.From));
        foreach (var r in mail.To.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            m.To.Add(MailboxAddress.Parse(r));
        if (m.To.Count == 0)
            throw new InvalidOperationException("Zpráva nemá příjemce.");
        m.Subject = mail.Subject;
        m.MessageId = $"{mail.Id:N}@pcr-mmch";
        m.Body = new TextPart("plain") { Text = BodyForSending(mail) };
        return m;
    }
}

/// <summary>Probuzení workeru hned po odeslání případu (jinak běží v intervalu).</summary>
public class OutboxSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try { _signal.Release(); } catch (SemaphoreFullException) { /* už signalizováno */ }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}

public class OutboxWorker(IServiceScopeFactory scopes, OutboxSignal signal, IOptions<NotificationOptions> options, ILogger<OutboxWorker> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.BackgroundDelivery)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!(await db.Database.GetPendingMigrationsAsync(stoppingToken)).Any())
                    await scope.ServiceProvider.GetRequiredService<OutboxService>().ProcessDueAsync(ct: stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Zpracování fronty avíz selhalo: {Error}", ex.Message);
            }
            try { await signal.WaitAsync(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
