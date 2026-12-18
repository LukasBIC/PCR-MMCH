using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Antivirus;

/// <summary>Probuzení pracovníka antiviru (nový soubor ke kontrole).</summary>
public class AntivirusSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);
    public void Notify() { try { _signal.Release(); } catch (SemaphoreFullException) { } }
    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}

public enum ScanBatchOutcome { Idle, Worked, Unavailable }

/// <summary>
/// Kontrola souborů ve stavu „Kontroluje se“ (po jednom, nejstarší první):
///  1) ZIP – vlastní kontrola (<see cref="ZipInspector"/>), 2) clamd INSTREAM.
/// Výsledek: Čistý / Zavirovaný (soubor do karantény, audit, bezpečnostní avízo) / Chyba kontroly.
/// Nedostupný clamd = soubor zůstává „Kontroluje se“ a zkusí se znovu – nezkontrolovaný soubor se nikdy neuvolní.
/// </summary>
public class AntivirusScanner(AppDbContext db, ClamdClient clamd, AuditService audit, Mail.OutboxService outbox, Mail.OutboxSignal outboxSignal,
    IOptions<AntivirusOptions> options, IOptions<StorageOptions> storage, TimeProvider time, ILogger<AntivirusScanner> log)
{
    private const UnixFileMode Mode0640 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
    private AntivirusOptions O => options.Value;

    /// <summary>Po zapnutí antiviru: soubory „Nekontrolováno“ (starší než antivir) zpět do fronty ke kontrole.</summary>
    public async Task<int> RequeueNotScannedAsync(CancellationToken ct = default)
    {
        var n = await db.Attachments
            .Where(a => a.Status == AttachmentStatus.Complete && a.ScanStatus == ScanStatus.NotScanned)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ScanStatus, ScanStatus.Pending).SetProperty(a => a.ScanAttempts, 0), ct);
        if (n > 0) log.LogInformation("Antivir: {Count} dříve nekontrolovaných souborů zařazeno ke kontrole.", n);
        return n;
    }

    /// <summary>Správce: soubory „Chyba kontroly“ znovu do fronty. Vrací počet.</summary>
    public async Task<int> RequeueErrorsAsync(CancellationToken ct = default)
    {
        var ids = await db.Attachments.Where(a => a.ScanStatus == ScanStatus.Error).Select(a => a.Id).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        await db.Attachments.Where(a => ids.Contains(a.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ScanStatus, ScanStatus.Pending).SetProperty(a => a.ScanAttempts, 0), ct);
        await audit.WriteAsync(AuditService.Actions.AttachmentRescanRequested, target: "antivirus", detail: $"souborů={ids.Count}", ct: ct);
        return ids.Count;
    }

    /// <summary>Zkontroluje čekající soubory (nejvýš <paramref name="max"/>). Při nedostupném clamd skončí hned.</summary>
    public async Task<ScanBatchOutcome> ProcessPendingAsync(int max = 20, CancellationToken ct = default)
    {
        var worked = false;
        for (var i = 0; i < max; i++)
        {
            db.ChangeTracker.Clear();
            var a = await db.Attachments
                .Where(x => x.Status == AttachmentStatus.Complete && x.ScanStatus == ScanStatus.Pending)
                .OrderBy(x => x.CompletedAt).FirstOrDefaultAsync(ct);
            if (a is null) break;
            if (!await ScanOneAsync(a, ct)) return ScanBatchOutcome.Unavailable;
            worked = true;
        }
        return worked ? ScanBatchOutcome.Worked : ScanBatchOutcome.Idle;
    }

    /// <summary>False = clamd nedostupný (soubor zůstává ve frontě).</summary>
    private async Task<bool> ScanOneAsync(Attachment a, CancellationToken ct)
    {
        var path = Path.Combine(storage.Value.Root, a.StorageKey);
        if (!File.Exists(path))
        {
            await FinishAsync(a, ScanStatus.Error, "soubor chybí v úložišti", null, ct);
            return true;
        }

        string? finding = null;
        if (a.IsArchive)
        {
            var inspector = new ZipInspector(O.ZipMaxUncompressedMb * 1024 * 1024, O.ZipMaxEntries, O.ZipMaxDepth, storage.Value.TempDir);
            finding = await inspector.InspectAsync(path, ct);
        }

        ClamdVersion? version = null;
        if (finding is null)
        {
            ClamdScanResult result;
            try
            {
                version = await clamd.VersionAsync(ct);
                await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                result = await clamd.ScanAsync(fs, ct);
            }
            catch (ClamdUnavailableException ex)
            {
                a.ScanAttempts++;
                a.ScanResult = Truncate(ex.Message, 500);
                // Vypršel čas u tohoto souboru (clamd jinak odpovídá) – po MaxTimeouts pokusech „Chyba kontroly“.
                if (ex.Timeout && a.ScanAttempts >= O.MaxTimeouts)
                {
                    await FinishAsync(a, ScanStatus.Error, $"kontrola opakovaně nedokončena ({ex.Message})", version, ct);
                    return true;
                }
                await SaveIgnoringRemovedAsync(a, ct);
                log.LogWarning("Antivir: soubor {AttachmentId} zatím nezkontrolován ({Error}); zkusí se znovu.", a.Id, ex.Message);
                return false;
            }
            switch (result.Verdict)
            {
                case ClamdVerdict.Clean:
                    await FinishAsync(a, ScanStatus.Clean, null, version, ct);
                    return true;
                case ClamdVerdict.Error:
                    await FinishAsync(a, ScanStatus.Error, "clamd: " + result.Detail, version, ct);
                    return true;
                default:
                    finding = result.Detail ?? "neznámý nález";
                    break;
            }
        }

        await QuarantineAsync(a, path, finding, version, ct);
        return true;
    }

    private async Task FinishAsync(Attachment a, ScanStatus status, string? result, ClamdVersion? version, CancellationToken ct)
    {
        a.ScanStatus = status;
        a.ScanResult = result is null ? null : Truncate(result, 500);
        a.ScanEngine = version?.Short;
        a.ScannedAt = time.GetUtcNow();
        audit.Add(status == ScanStatus.Clean ? AuditService.Actions.AttachmentScanClean : AuditService.Actions.AttachmentScanError,
            caseId: a.CaseId, target: $"attachment:{a.Id}",
            detail: $"engine={a.ScanEngine ?? "-"}" + (result is null ? "" : $"; chyba={a.ScanResult}"), success: status == ScanStatus.Clean,
            userName: "antivir");
        await SaveIgnoringRemovedAsync(a, ct);
        if (status == ScanStatus.Error)
            log.LogError("Antivir: kontrola souboru {AttachmentId} selhala: {Error}", a.Id, result);
    }

    /// <summary>Přesun do karantény (stejný oddíl = atomické přejmenování), popis .json bez obsahu souboru, audit a avízo.</summary>
    private async Task QuarantineAsync(Attachment a, string path, string finding, ClamdVersion? version, CancellationToken ct)
    {
        var key = $"quarantine/{a.Id:N}";
        var target = Path.Combine(storage.Value.Root, key);
        Directory.CreateDirectory(storage.Value.QuarantineDir);
        File.Move(path, target, overwrite: false);
        var now = time.GetUtcNow();
        var handover = await db.Handovers.AsNoTracking().Where(h => h.CaseId == a.CaseId).Select(h => h.Number).FirstOrDefaultAsync(ct);
        var uploader = await db.Users.AsNoTracking().Where(u => u.Id == a.UploadedById).Select(u => u.UserName).FirstOrDefaultAsync(ct);
        var info = new
        {
            attachmentId = a.Id, caseId = a.CaseId, handover, originalFileName = a.OriginalFileName, sizeBytes = a.SizeBytes, sha256 = a.Sha256,
            contentType = a.ContentType, uploadedBy = uploader, uploadedAt = a.CompletedAt, finding, engine = version?.Short, quarantinedAt = now,
        };
        var json = target + ".json";
        await File.WriteAllTextAsync(json, JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }), ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(json, Mode0640);

        a.StorageKey = key;
        a.ScanStatus = ScanStatus.Infected;
        a.ScanResult = Truncate(finding, 500);
        a.ScanEngine = version?.Short ?? (finding.StartsWith("PcrMmch.", StringComparison.Ordinal) ? "kontrola archivu v aplikaci" : null);
        a.ScannedAt = now;
        audit.Add(AuditService.Actions.AttachmentInfected, caseId: a.CaseId, target: $"attachment:{a.Id}",
            detail: $"nález={finding}; sha256={a.Sha256}; velikost={a.SizeBytes}; karanténa={key}" + (handover is null ? "" : $"; předání={handover}"),
            success: false, userName: "antivir");
        var description = ZipInspector.Describe(finding);
        outbox.EnqueueSecurityNotice(
            what: "Zachycen zavirovaný nebo podezřelý soubor",
            account: uploader ?? a.UploadedById.ToString(),
            detail: $"nález {finding}{(description is null ? "" : $" ({description})")}; příloha {a.Id}; SHA-256 {a.Sha256}; " +
                    $"velikost {a.SizeBytes} B; {(handover is null ? "rozpracovaný případ" : $"předání {handover}")}. Soubor je v karanténě ({key}), nikomu nepřístupný.",
            actor: "antivirová kontrola", source: "nahraný soubor", aboutFile: true);
        await SaveIgnoringRemovedAsync(a, ct);
        outboxSignal.Notify();
        log.LogWarning("Antivir: soubor {AttachmentId} – nález {Finding}; přesunut do karantény.", a.Id, finding);
    }

    /// <summary>Příloha mohla být mezitím odebrána (PČR) nebo skartována – pak se změna stavu zahodí.</summary>
    private async Task SaveIgnoringRemovedAsync(Attachment a, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            // Audit a avízo o nálezu se zapíšou i tak (soubor v karanténě zůstává); změna stavu odebrané přílohy se zahodí.
            log.LogInformation("Antivir: příloha {AttachmentId} byla během kontroly odebrána.", a.Id);
            db.Entry(a).State = EntityState.Detached;
            await db.SaveChangesAsync(ct);
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
}

/// <summary>Pracovník na pozadí: čeká na signál z uploadu nebo pravidelně kontroluje frontu; nedostupný clamd zkouší znovu.</summary>
public class AntivirusWorker(IServiceScopeFactory scopes, AntivirusSignal signal, IOptions<AntivirusOptions> options, ILogger<AntivirusWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            log.LogWarning("Antivirová kontrola je VYPNUTÁ (Antivirus:Enabled=false) – nové soubory budou „Nekontrolováno“.");
            return;
        }
        if (!options.Value.BackgroundWorker) return;
        log.LogInformation("Antivirová kontrola zapnuta: {Host}:{Port}.", options.Value.Host, options.Value.Port);
        var requeued = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = TimeSpan.FromSeconds(30);
            try
            {
                using var scope = scopes.CreateScope();
                var scanner = scope.ServiceProvider.GetRequiredService<AntivirusScanner>();
                if (!requeued) { await scanner.RequeueNotScannedAsync(stoppingToken); requeued = true; }
                var outcome = await scanner.ProcessPendingAsync(ct: stoppingToken);
                wait = outcome switch
                {
                    ScanBatchOutcome.Worked => TimeSpan.Zero,
                    ScanBatchOutcome.Unavailable => TimeSpan.FromSeconds(Math.Max(5, options.Value.RetrySeconds)),
                    _ => wait,
                };
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                log.LogError(ex, "Antivir: chyba při zpracování fronty kontroly");
                wait = TimeSpan.FromSeconds(Math.Max(5, options.Value.RetrySeconds));
            }
            if (wait > TimeSpan.Zero)
            {
                try { await signal.WaitAsync(wait, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
