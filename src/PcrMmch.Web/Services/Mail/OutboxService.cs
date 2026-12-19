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
    AuditService audit, OutboxSignal signal, IOptions<StorageOptions> storage, IOptions<FilingOptions> filing, FilingService filingService)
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
                // Avízo k předání: členové skupiny podle aktuálního (platného) druhu, kteří avízo ještě nemají;
                // bez členů záložní adresy z konfigurace.
                var kind = mail.CaseId is { } cid
                    ? await db.Cases.Where(c => c.Id == cid).Select(Case.OffenseKindEffective).FirstOrDefaultAsync()
                    : OffenseKind.Unspecified;
                var list = (await CaseNoticeRecipientsAsync(kind)).Recipients;
                if (mail.CaseId is { } caseId)
                {
                    var (users, addresses) = await NotifiedAsync(caseId);
                    list = list.Where(r => !(r.UserId is { } u && users.Contains(u)) && !addresses.Contains(r.Email)).ToList();
                }
                recipients = list.Select(r => r.Email).ToArray();
                if (list.Count == 1) mail.RecipientUserId = list[0].UserId;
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
    /// ZÁLOŽNÍ adresy z konfigurace (NOTIFY_TRAFFIC_RECIPIENTS / NOTIFY_GENERAL_RECIPIENTS, jinak NOTIFY_RECIPIENTS).
    /// Od 0.11.0 se avíza posílají členům skupin MMCH; záložní adresy jen pro skupinu, která nemá nikoho.
    /// Neurčeno = adresy obou skupin.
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
        AuditService.Actions.PasswordReset, AuditService.Actions.UserRoleChanged, AuditService.Actions.UserGroupsChanged, AuditService.Actions.UserUnitChanged,
        AuditService.Actions.UserDeleted, AuditService.Actions.UserAnonymized,
    ];

    /// <summary>
    /// Bezpečnostní avízo o změně účtu (S1): kdo, komu, co a kdy. Nikdy heslo ani údaje o případech.
    /// Zakládá se v kontextu volajícího – uloží se spolu s auditní událostí.
    /// </summary>
    public OutboxEmail EnqueueSecurityNotice(string what, string account, string? detail, string actor, string source, bool aboutFile = false)
    {
        var b = branding.Value;
        var now = time.GetUtcNow();
        var detailLine = string.IsNullOrWhiteSpace(detail) ? "-" : detail;
        var body = $"""
            Dobrý den,

            {(aboutFile ? $"antivirová kontrola v aplikaci {b.AppTitle} zachytila nahraný soubor." : $"v aplikaci {b.AppTitle} došlo k bezpečnostně významné změně uživatelského účtu.")}

            Akce: {what}
            {(aboutFile ? "Nahrál" : "Účet")}: {account}
            Podrobnosti: {detailLine}
            Provedl: {actor} (zdroj: {source})
            Čas: {AppTime.Format(now)}

            {(aboutFile ? "Soubor není nikomu přístupný. Postup: docs/ANTIVIR.md (karanténa), auditní log." : "Pokud změnu neočekáváte, ověřte ji u správce aplikace a v auditním logu.")}
            {(aboutFile ? "Zpráva neobsahuje soubor, jeho název ani údaje o přestupci." : "Zpráva neobsahuje hesla ani údaje o případech.")} Byla vygenerována automaticky, neodpovídejte na ni.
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

    /// <summary>Adresát avíza k případu: uživatel MMCH (UserId) nebo záložní adresa z konfigurace (UserId null).</summary>
    public sealed record NoticeRecipient(Guid? UserId, string Email, string? UserName = null);

    /// <summary>Příjemci avíz pro jednu skupinu MMCH: členové, nebo (když skupina nemá nikoho) záložní adresy.</summary>
    public sealed record GroupRecipients(MmchGroups Group, IReadOnlyList<NoticeRecipient> Members, string[] Fallback)
    {
        public bool UsesFallback => Members.Count == 0;
        public IReadOnlyList<NoticeRecipient> Effective => UsesFallback ? Fallback.Select(a => new NoticeRecipient(null, a)).ToList() : Members;
    }

    /// <summary>
    /// Aktivní nesmazaní uživatelé MMCH s e-mailem, kteří mají danou skupinu. Skupiny a stav se čtou z databáze
    /// v okamžiku avíza – změna skupiny se projeví u dalšího avíza.
    /// </summary>
    public async Task<GroupRecipients> GroupRecipientsAsync(MmchGroups mmchGroup, CancellationToken ct = default)
    {
        var members = await (from u in db.Users
                             join ur in db.UserRoles on u.Id equals ur.UserId
                             join r in db.Roles on ur.RoleId equals r.Id
                             where r.Name == Roles.Mmch && u.IsActive && u.DeletedAt == null && u.Email != null && u.Email != ""
                                   && (u.MmchGroups & mmchGroup) == mmchGroup
                             orderby u.UserName
                             select new NoticeRecipient(u.Id, u.Email!, u.UserName)).ToListAsync(ct);
        var fallback = RecipientsFor(mmchGroup == MmchGroups.Traffic ? OffenseKind.Traffic : OffenseKind.General);
        return new(mmchGroup, members, fallback);
    }

    /// <summary>Skupiny, kterým patří avízo k druhu: Dopravní / Obecný a ostatní, Neurčeno = obě.</summary>
    public static MmchGroups[] GroupsFor(OffenseKind kind) => kind switch
    {
        OffenseKind.Traffic => [MmchGroups.Traffic],
        OffenseKind.General => [MmchGroups.General],
        _ => [MmchGroups.Traffic, MmchGroups.General],
    };

    /// <summary>Příjemci avíza k případu daného druhu; každá adresa nejvýše jednou (člen obou skupin, sdílená adresa).</summary>
    public async Task<(IReadOnlyList<NoticeRecipient> Recipients, IReadOnlyList<GroupRecipients> Groups)> CaseNoticeRecipientsAsync(OffenseKind kind, CancellationToken ct = default)
    {
        var groups = new List<GroupRecipients>();
        foreach (var g in GroupsFor(kind)) groups.Add(await GroupRecipientsAsync(g, ct));
        var all = groups.SelectMany(g => g.Effective).DistinctBy(r => r.Email, StringComparer.OrdinalIgnoreCase).ToList();
        return (all, groups);
    }

    /// <summary>Kdo už k případu avízo o předání má (uživatelé i adresy) – max. 1 e-mail na případ a adresáta.</summary>
    private async Task<(HashSet<Guid> Users, HashSet<string> Addresses)> NotifiedAsync(Guid caseId, CancellationToken ct = default)
    {
        var sent = await db.OutboxEmails.AsNoTracking().Where(m => m.CaseId == caseId && m.Kind == OutboxKind.Handover)
            .Select(m => new { m.RecipientUserId, m.To }).ToListAsync(ct);
        // Avíza ze stejného požadavku, ještě neuložená.
        var pending = db.ChangeTracker.Entries<OutboxEmail>().Where(e => e.State == EntityState.Added
            && e.Entity.CaseId == caseId && e.Entity.Kind == OutboxKind.Handover).Select(e => new { e.Entity.RecipientUserId, e.Entity.To });
        var users = new HashSet<Guid>();
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in sent.Concat(pending))
        {
            if (m.RecipientUserId is { } u) users.Add(u);
            foreach (var a in m.To.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) addresses.Add(a);
        }
        return (users, addresses);
    }

    /// <summary>
    /// Avíza k předání pro MMCH (0.11.0): každý aktivní uživatel MMCH ze skupiny odpovídající druhu dostane vlastní
    /// e-mail, nejvýše jeden na případ (kdo ho už dostal – i při předchozím druhu – další nedostane). Skupina bez
    /// členů s e-mailem → záložní adresy z konfigurace. Nikdo → jedno selhané avízo bez příjemců (vidí ho administrátor).
    /// Text záměrně BEZ údajů o přestupci, ČJ, názvu i videa – jen číslo předání, čas, počet souborů, druh a odkaz.
    /// <paramref name="reassigned"/> = avízo nové skupině po opravě nebo zařazení druhu v MMCH.
    /// </summary>
    public async Task<int> EnqueueHandoverNoticesAsync(Guid caseId, string handoverNumber, DateTimeOffset submittedAt, int attachmentCount,
        OffenseKind kind, bool reassigned = false, CancellationToken ct = default)
    {
        var b = branding.Value;
        var intro = reassigned
            ? $"v aplikaci {b.AppTitle} byl případ zařazen jako „{CaseDisplay.KindLabel(kind)}“ a nově patří vaší skupině."
            : $"v aplikaci {b.AppTitle} bylo přijato nové předání od organizace {b.SenderName}.";
        // Odkaz se do uloženého textu NEVKLÁDÁ: doplní se až při odeslání z aktuální veřejné adresy.
        var body = $"""
            Dobrý den,

            {intro}

            Číslo předání: {handoverNumber}
            Odesláno: {AppTime.Format(submittedAt)}
            Počet videozáznamů: {attachmentCount}
            Druh přestupku: {CaseDisplay.KindLabel(kind)}

            {LinkLinePrefix}{LinkPlaceholder}

            Zpráva neobsahuje osobní údaje ani videozáznamy. Byla vygenerována automaticky, neodpovídejte na ni.
            """;
        var subject = reassigned ? $"Předání videozáznamu {handoverNumber} – zařazeno do vaší skupiny" : $"Nové předání videozáznamu {handoverNumber}";
        var (recipients, _) = await CaseNoticeRecipientsAsync(kind, ct);
        var (users, addresses) = await NotifiedAsync(caseId, ct);
        var fresh = recipients.Where(r => !(r.UserId is { } u && users.Contains(u)) && !addresses.Contains(r.Email)).ToList();
        var now = time.GetUtcNow();
        foreach (var r in fresh)
            db.OutboxEmails.Add(new OutboxEmail
            {
                Id = Guid.NewGuid(), CreatedAt = now, To = r.Email, RecipientUserId = r.UserId, Subject = subject, Body = body,
                Status = OutboxStatus.Pending, NextAttemptAt = now, CaseId = caseId,
            });
        if (recipients.Count == 0 && !reassigned)
        {
            // Předání se nesmí zablokovat – zpráva se uloží jako selhaná a je vidět v provozním přehledu.
            db.OutboxEmails.Add(new OutboxEmail
            {
                Id = Guid.NewGuid(), CreatedAt = now, To = "", Subject = subject, Body = body, CaseId = caseId,
                Status = OutboxStatus.Failed, NextAttemptAt = now,
                LastError = "Skupina MMCH nemá žádného aktivního uživatele s e-mailem a nejsou nastaveny záložní adresy.",
            });
            log.LogWarning("Avízo k předání {Number} nelze doručit: skupina nemá příjemce", handoverNumber);
        }
        return fresh.Count;
    }

    /// <summary>„Vaše heslo bylo změněno“ – jen uživateli samotnému (bez hesla); null = uživatel nemá e-mail.</summary>
    public OutboxEmail? EnqueuePasswordChangedNotice(AppUser user, string? ip)
    {
        if (string.IsNullOrWhiteSpace(user.Email)) return null;
        var b = branding.Value;
        var now = time.GetUtcNow();
        var mail = new OutboxEmail
        {
            Id = Guid.NewGuid(),
            Kind = OutboxKind.UserNotice,
            CreatedAt = now,
            To = user.Email.Trim(),
            RecipientUserId = user.Id,
            Subject = $"Vaše heslo bylo změněno – {b.AppTitle}",
            Body = $"""
                Dobrý den,

                heslo k vašemu účtu {user.UserName} v aplikaci {b.AppTitle} bylo změněno.

                Čas: {AppTime.Format(now)}
                Adresa, ze které ke změně došlo: {ip ?? "neuvedena"}

                Ostatní přihlášení k účtu byla ukončena. Pokud jste heslo neměnili, kontaktujte neprodleně správce aplikace.
                Zpráva neobsahuje heslo. Byla vygenerována automaticky, neodpovídejte na ni.
                """,
            Status = OutboxStatus.Pending,
            NextAttemptAt = now,
        };
        db.OutboxEmails.Add(mail);
        return mail;
    }

    /// <summary>
    /// Týdenní souhrn případů ke skartaci (po termínu a do <paramref name="warnDays"/> dní) pro členy skupin MMCH podle druhu
    /// (skupina bez členů → záložní adresy); každý adresát jednu zprávu jen s případy svých skupin.
    /// Jen čísla předání, druh, datum skartace a stav – bez údajů o případu a přestupci.
    /// </summary>
    public async Task EnqueueShredDigestAsync(IReadOnlyList<Admin.ShredDigestItem> items, DateOnly today, int warnDays, CancellationToken ct = default)
    {
        var baseUrl = notifications.Value.PublicBaseUrl;
        var link = string.IsNullOrWhiteSpace(baseUrl) ? "v aplikaci: Přehled → K výmazu" : $"{baseUrl.TrimEnd('/')}/Mmch/Skartace";
        var now = time.GetUtcNow();
        var byGroup = new Dictionary<MmchGroups, IReadOnlyList<NoticeRecipient>>();
        foreach (var g in new[] { MmchGroups.Traffic, MmchGroups.General })
            byGroup[g] = (await GroupRecipientsAsync(g, ct)).Effective;
        var perAddress = new Dictionary<string, (Guid? UserId, List<Admin.ShredDigestItem> Items)>(StringComparer.OrdinalIgnoreCase);
        var orphans = new List<Admin.ShredDigestItem>();
        foreach (var i in items)
        {
            var recipients = GroupsFor(i.Kind).SelectMany(g => byGroup[g]).DistinctBy(r => r.Email, StringComparer.OrdinalIgnoreCase).ToList();
            if (recipients.Count == 0) orphans.Add(i);
            foreach (var r in recipients)
            {
                if (!perAddress.TryGetValue(r.Email, out var entry)) perAddress[r.Email] = entry = (r.UserId, []);
                entry.Items.Add(i);
            }
        }
        var batches = perAddress.Select(p => (To: p.Key, p.Value.UserId, p.Value.Items)).ToList();
        if (orphans.Count > 0) batches.Add(("", null, orphans));
        foreach (var (to, userId, group) in batches)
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

                souhrn případů vašich skupin, u kterých nastal termín skartace nebo nastane do {warnDays} dní:

                {string.Join(Environment.NewLine, lines)}

                Po termínu systém případ automaticky vymaže (videa, protokol i evidenci). Výmaz zablokuje
                pozastavení skartace (požádejte administrátora) nebo dosud nepotvrzené převzetí.

                Přehled: {link}

                Zpráva neobsahuje osobní údaje. Byla vygenerována automaticky, neodpovídejte na ni.
                """;
            var mail = new OutboxEmail
            {
                Id = Guid.NewGuid(),
                Kind = OutboxKind.ShredDigest,
                CreatedAt = now,
                To = to,
                RecipientUserId = userId,
                Subject = $"Skartace – případy po termínu nebo do {warnDays} dní: {group.Count}",
                Body = body,
                Status = OutboxStatus.Pending,
                NextAttemptAt = now,
            };
            if (to.Length == 0)
            {
                mail.Status = OutboxStatus.Failed;
                mail.LastError = "Skupina MMCH nemá žádného aktivního uživatele s e-mailem a nejsou nastaveny záložní adresy.";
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
                await transport.SendAsync(await BuildMessageAsync(mail, ct), ct);
                mail.Status = OutboxStatus.Sent;
                mail.SentAt = time.GetUtcNow();
                mail.LastError = null;
                sent++;
                AuditFiling(mail, AuditService.Actions.FilingSent, true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var error = ex is PermanentMailException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
                mail.LastError = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
                // Trvalá chyba (příloha nad limit, chybějící protokol) – opakování nepomůže.
                var final = mail.Attempts >= maxAttempts || ex is PermanentMailException;
                AuditFiling(mail, final ? AuditService.Actions.FilingFailed : AuditService.Actions.FilingAttemptFailed, false);
                if (final)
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

    /// <summary>Výsledek doručení zprávy do podatelny do auditu (kdo = system, adresa, pokus, chyba).</summary>
    private void AuditFiling(OutboxEmail mail, string action, bool success)
    {
        if (mail.Kind != OutboxKind.Filing) return;
        var detail = $"adresa: {mail.To}; pokus {mail.Attempts}" + (mail.CaseId is null ? "; testovací e-mail" : "")
            + (success ? "" : $"; chyba: {mail.LastError}");
        audit.Add(action, caseId: mail.CaseId, target: $"outbox:{mail.Id}", detail: detail.Length > 2000 ? detail[..2000] : detail, success: success,
            userName: "system");
    }

    /// <summary>
    /// PDF pro zprávu do podatelny: protokol případu z úložiště (ověřené SHA-256), u testu testovací PDF.
    /// Chybějící / změněný protokol nebo překročený limit = trvalá chyba.
    /// </summary>
    private async Task<(string FileName, byte[] Bytes)> FilingAttachmentAsync(OutboxEmail mail, CancellationToken ct)
    {
        string name;
        byte[] bytes;
        if (mail.CaseId is not { } caseId)
        {
            name = "TEST-podatelna.pdf";
            bytes = filingService.TestPdf();
        }
        else
        {
            var h = await db.Handovers.AsNoTracking().Where(x => x.CaseId == caseId)
                .Select(x => new { x.Number, x.ProtocolStorageKey, x.ProtocolSha256 }).FirstOrDefaultAsync(ct)
                ?? throw new PermanentMailException("Případ nemá předávací protokol.");
            var path = Path.Combine(storage.Value.Root, h.ProtocolStorageKey);
            if (string.IsNullOrEmpty(h.ProtocolStorageKey) || !File.Exists(path))
                throw new PermanentMailException($"Protokol {h.Number} není v úložišti (případ mohl být skartován).");
            var size = new FileInfo(path).Length;
            if (size > filing.Value.MaxAttachmentBytes)
                throw new PermanentMailException($"Protokol {h.Number} má {size / 1024} KB, limit přílohy je {filing.Value.MaxAttachmentMb} MB (FILING_MAX_ATTACHMENT_MB).");
            bytes = await File.ReadAllBytesAsync(path, ct);
            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) != h.ProtocolSha256)
                throw new PermanentMailException($"Protokol {h.Number} nesouhlasí s uloženým SHA-256 – neodesílá se.");
            name = $"{h.Number}.pdf";
        }
        if (bytes.Length > filing.Value.MaxAttachmentBytes)
            throw new PermanentMailException($"Příloha má {bytes.Length / 1024} KB, limit je {filing.Value.MaxAttachmentMb} MB.");
        return (name, bytes);
    }

    private async Task<MimeMessage> BuildMessageAsync(OutboxEmail mail, CancellationToken ct)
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
        var text = new TextPart("plain") { Text = BodyForSending(mail) };
        if (mail.Kind == OutboxKind.Filing)
        {
            var (fileName, pdf) = await FilingAttachmentAsync(mail, ct);
            var builder = new BodyBuilder { TextBody = text.Text };
            builder.Attachments.Add(fileName, pdf, new ContentType("application", "pdf"));
            m.Body = builder.ToMessageBody();
        }
        else
            m.Body = text;
        return m;
    }
}

/// <summary>Chyba doručení, kterou opakování nevyřeší (zpráva hned přejde do stavu Selhalo).</summary>
public class PermanentMailException(string message) : Exception(message);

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
