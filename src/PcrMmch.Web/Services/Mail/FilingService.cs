using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Mail;

/// <summary>Aktuální nastavení podatelny (z app_settings, jinak výchozí: vypnuto).</summary>
public sealed record FilingSettings(bool Enabled, string Address, DateTimeOffset? UpdatedAt, string? UpdatedBy);

/// <summary>Výsledek uložení nastavení / zařazení testu.</summary>
public sealed record FilingResult(bool Ok, string? Error = null, bool Changed = true);

/// <summary>Stav odeslání protokolu jednoho případu do podatelny (detail MMCH).</summary>
public sealed record FilingStatus(OutboxStatus Status, string To, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset? SentAt,
    DateTimeOffset NextAttemptAt, string? LastError);

/// <summary>
/// Odesílání zapečetěného PDF protokolu do podatelny / spisové služby (0.13.0). Zapnutí a adresu mění administrátor
/// v aplikaci; VÝCHOZÍ STAV = VYPNUTO (chybí záznam v app_settings). Protokol se zařazuje do outboxu ve stejné transakci
/// jako odeslání případu – výpadek SMTP odeslání neblokuje. Případy odeslané v době vypnutí se nedoposílají.
/// </summary>
public class FilingService(AppDbContext db, AuditService audit, OutboxSignal signal, IOptions<FilingOptions> options,
    IOptions<BrandingOptions> branding, TimeProvider time)
{
    public const string EnabledKey = "filing.enabled";
    public const string AddressKey = "filing.address";
    public const int AddressMax = 254;
    public const string TestSubjectPrefix = "TEST – ";

    public FilingOptions Options => options.Value;

    public async Task<FilingSettings> GetAsync(CancellationToken ct = default)
    {
        var rows = await db.AppSettings.AsNoTracking().Where(s => s.Key == EnabledKey || s.Key == AddressKey).ToListAsync(ct);
        var enabled = rows.FirstOrDefault(r => r.Key == EnabledKey);
        var address = rows.FirstOrDefault(r => r.Key == AddressKey);
        var last = rows.OrderByDescending(r => r.UpdatedAt).FirstOrDefault();
        string? by = null;
        if (last?.UpdatedById is { } uid)
            by = await db.Users.Where(u => u.Id == uid).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new(enabled?.Value == "true",
            string.IsNullOrWhiteSpace(address?.Value) ? options.Value.DefaultAddress : address.Value,
            last?.UpdatedAt, by);
    }

    /// <summary>Jedna platná e-mailová adresa (bez jména, bez více příjemců); null = v pořádku.</summary>
    public static string? ValidateAddress(string? address)
    {
        var a = address?.Trim() ?? "";
        if (a.Length == 0) return "Zadejte e-mailovou adresu podatelny.";
        if (a.Length > AddressMax) return $"Adresa může mít nejvýše {AddressMax} znaků.";
        if (a.IndexOfAny([',', ';', ' ', '<', '>']) >= 0 || !MailboxAddress.TryParse(a, out var m) || m.Address != a
            || !a.Contains('@') || a.StartsWith('@') || a.EndsWith('@') || !a[(a.IndexOf('@') + 1)..].Contains('.'))
            return "Zadejte jednu platnou e-mailovou adresu (např. podatelna@mesto.cz).";
        return null;
    }

    /// <summary>Uloží přepínač a adresu; každá změna jde do auditu se starými a novými hodnotami.</summary>
    public async Task<FilingResult> UpdateAsync(bool enabled, string? address, Guid? userId, CancellationToken ct = default)
    {
        var a = address?.Trim() ?? "";
        if (ValidateAddress(a) is { } err) return new(false, err);
        var current = await GetAsync(ct);
        var changes = new List<string>();
        if (current.Enabled != enabled) changes.Add($"odesílání: {OnOff(current.Enabled)} → {OnOff(enabled)}");
        if (!string.Equals(current.Address, a, StringComparison.Ordinal)) changes.Add($"adresa: {current.Address} → {a}");
        if (changes.Count == 0) return new(true, Changed: false);

        var now = time.GetUtcNow();
        await UpsertAsync(EnabledKey, enabled ? "true" : "false", now, userId, ct);
        await UpsertAsync(AddressKey, a, now, userId, ct);
        audit.Add(AuditService.Actions.FilingSettingsChanged, target: "podatelna", detail: string.Join("; ", changes));
        await db.SaveChangesAsync(ct);
        return new(true);
    }

    private static string OnOff(bool v) => v ? "zapnuto" : "vypnuto";

    private async Task UpsertAsync(string key, string value, DateTimeOffset now, Guid? userId, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.AppSettings.Add(row = new AppSetting { Key = key });
        row.Value = value;
        row.UpdatedAt = now;
        row.UpdatedById = userId;
    }

    /// <summary>
    /// Volá se uvnitř transakce odeslání případu: při zapnutém odesílání zařadí protokol do outboxu (uloží se spolu
    /// s předáním). Vrací true, pokud byl zařazen.
    /// </summary>
    public async Task<bool> EnqueueProtocolAsync(Guid caseId, string handoverNumber, string caseNumber, DateTimeOffset submittedAt,
        CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        if (!s.Enabled) return false;
        var b = branding.Value;
        var now = time.GetUtcNow();
        var mail = new OutboxEmail
        {
            Id = Guid.NewGuid(),
            Kind = OutboxKind.Filing,
            CreatedAt = now,
            To = s.Address,
            CaseId = caseId,
            Subject = $"Předávací protokol {handoverNumber} – ČJ {caseNumber}",
            Body = $"""
                Dobrý den,

                v příloze zasíláme předávací protokol {handoverNumber} (ČJ {caseNumber}) o předání videozáznamů
                od organizace {b.SenderName} organizaci {b.RecipientName}, odeslaný {AppTime.Format(submittedAt)}.

                Protokol je zapečetěné PDF vygenerované aplikací {b.AppTitle}. Videozáznamy se e-mailem neposílají,
                jsou k dispozici v aplikaci.

                Zpráva byla vygenerována automaticky, neodpovídejte na ni.
                """,
            Status = OutboxStatus.Pending,
            NextAttemptAt = now,
        };
        db.OutboxEmails.Add(mail);
        audit.Add(AuditService.Actions.FilingQueued, caseId: caseId, target: handoverNumber, detail: $"adresa: {s.Address}");
        return true;
    }

    /// <summary>Testovací e-mail s testovacím PDF na aktuálně uloženou adresu (i při vypnutém odesílání).</summary>
    public async Task<FilingResult> EnqueueTestAsync(CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        if (ValidateAddress(s.Address) is { } err) return new(false, err);
        var b = branding.Value;
        var now = time.GetUtcNow();
        var mail = new OutboxEmail
        {
            Id = Guid.NewGuid(),
            Kind = OutboxKind.Filing,
            CreatedAt = now,
            To = s.Address,
            Subject = $"{TestSubjectPrefix}zkušební e-mail do podatelny – {b.AppTitle}",
            Body = $"""
                TEST – NEZAKLÁDAT DO SPISOVÉ SLUŽBY

                Dobrý den,

                toto je zkušební zpráva aplikace {b.AppTitle} ({b.RecipientName}), kterou správce odeslal
                k ověření doručení do podatelny. V příloze je testovací PDF bez jakýchkoli údajů o případech.

                Čas zařazení: {AppTime.Format(now)}
                Odesílání protokolů je nyní: {(s.Enabled ? "ZAPNUTO" : "VYPNUTO")}

                Zpráva byla vygenerována automaticky, neodpovídejte na ni.
                """,
            Status = OutboxStatus.Pending,
            NextAttemptAt = now,
        };
        db.OutboxEmails.Add(mail);
        audit.Add(AuditService.Actions.FilingTestQueued, target: $"outbox:{mail.Id}", detail: $"adresa: {s.Address}");
        await db.SaveChangesAsync(ct);
        signal.Notify();
        return new(true);
    }

    /// <summary>Poslední zprávy do podatelny (pro administraci) – bez obsahu případů.</summary>
    public Task<List<OutboxEmail>> RecentAsync(int count = 10, CancellationToken ct = default) =>
        db.OutboxEmails.AsNoTracking().Where(m => m.Kind == OutboxKind.Filing).OrderByDescending(m => m.CreatedAt).Take(count).ToListAsync(ct);

    /// <summary>Stav odeslání protokolu případu do podatelny (nejnovější zpráva); null = neodesílalo se.</summary>
    public Task<FilingStatus?> StatusForCaseAsync(Guid caseId, CancellationToken ct = default) =>
        db.OutboxEmails.AsNoTracking().Where(m => m.CaseId == caseId && m.Kind == OutboxKind.Filing).OrderByDescending(m => m.CreatedAt)
            .Select(m => new FilingStatus(m.Status, m.To, m.Attempts, m.CreatedAt, m.SentAt, m.NextAttemptAt, m.LastError))
            .FirstOrDefaultAsync(ct);

    /// <summary>Předmět pro administraci bez ČJ (administrátor nemá vidět údaje případů).</summary>
    public static string AdminSubject(OutboxEmail m)
    {
        if (m.Kind != OutboxKind.Filing) return m.Subject;
        var i = m.Subject.IndexOf(" – ČJ ", StringComparison.Ordinal);
        return i < 0 ? m.Subject : m.Subject[..i];
    }

    /// <summary>Testovací PDF (jedna strana, jasně označené TEST, bez údajů o případech).</summary>
    public byte[] TestPdf()
    {
        var b = branding.Value;
        var l = new Handovers.PdfLayout();
        l.Header(b.PdfLogoFile(), b.AppTitle, $"{b.LegalEntity} · {b.AppTitle}", "TEST – zkušební dokument pro podatelnu");
        l.Space(12);
        l.Paragraph("TEST – NEZAKLÁDAT DO SPISOVÉ SLUŽBY.", 14, Handovers.PdfLayout.Blue);
        l.Space(8);
        l.Paragraph($"Zkušební PDF aplikace {b.AppTitle} k ověření doručení příloh do podatelny. Neobsahuje údaje o případech.", 10);
        l.Paragraph($"Vygenerováno: {AppTime.Format(time.GetUtcNow())}", 10);
        return l.Build();
    }
}
