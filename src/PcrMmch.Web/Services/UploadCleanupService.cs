using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

/// <summary>
/// Úklid nedokončených uploadů:
///  - při startu: přílohy ve stavu Uploading založené před startem procesu → Failed (upload restart nepřežije),
///  - pravidelně: Uploading starší než Storage:StaleUploadHours → Failed,
///  - dočasné soubory v tmp/ bez odpovídajícího probíhajícího uploadu a starší než limit → smazat.
/// Aplikace běží jako jediná instance (samostatné nasazení), proto je úklid při startu bezpečný.
/// </summary>
public class UploadCleanupService(IServiceScopeFactory scopes, TimeProvider time, ILogger<UploadCleanupService> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var processStart = time.GetUtcNow();
        await RunSafeAsync(processStart, stoppingToken);
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await RunSafeAsync(null, stoppingToken);
    }

    private async Task RunSafeAsync(DateTimeOffset? processStart, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
            {
                log.LogWarning("Úklid uploadů přeskočen: databáze nemá aplikované migrace.");
                return;
            }
            await RunAsync(scope.ServiceProvider, processStart, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Např. neaplikované migrace – úklid se zopakuje při dalším běhu.
            log.LogWarning("Úklid uploadů se nezdařil: {Error}", ex.Message);
        }
    }

    /// <summary>Jeden průchod úklidu. <paramref name="interruptedBefore"/> = čas startu procesu (jen při startu).</summary>
    public static async Task<int> RunAsync(IServiceProvider sp, DateTimeOffset? interruptedBefore, CancellationToken ct = default)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var o = sp.GetRequiredService<IOptions<StorageOptions>>().Value;
        var time = sp.GetRequiredService<TimeProvider>();
        var audit = sp.GetRequiredService<AuditService>();
        var uploads = sp.GetRequiredService<UploadService>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger<UploadCleanupService>();

        var staleBefore = time.GetUtcNow().AddHours(-o.StaleUploadHours);
        var limit = interruptedBefore is { } start && start > staleBefore ? start : staleBefore;
        var reason = interruptedBefore is not null
            ? "Nahrávání bylo přerušeno restartem aplikace."
            : $"Nahrávání nebylo dokončeno do {o.StaleUploadHours} h.";

        var stale = await db.Attachments
            .Where(a => a.Status == AttachmentStatus.Uploading && a.CreatedAt < limit)
            .ToListAsync(ct);
        foreach (var a in stale)
        {
            a.Status = AttachmentStatus.Failed;
            a.FailureReason = reason;
            audit.Add(AuditService.Actions.AttachmentCleanup, caseId: a.CaseId, target: $"attachment:{a.Id}", detail: reason,
                success: false, userName: "system");
        }
        if (stale.Count > 0)
            await db.SaveChangesAsync(ct);
        foreach (var a in stale)
            uploads.TryDelete(uploads.TempPath(a.Id));

        // Osiřelé dočasné soubory (např. po pádu procesu uprostřed zápisu).
        var active = (await db.Attachments.Where(a => a.Status == AttachmentStatus.Uploading).Select(a => a.Id).ToListAsync(ct))
            .Select(id => $"{id:N}.part").ToHashSet();
        var orphans = 0;
        if (Directory.Exists(o.TempDir))
        {
            foreach (var f in new DirectoryInfo(o.TempDir).EnumerateFiles("*.part"))
            {
                if (active.Contains(f.Name) || f.LastWriteTimeUtc > staleBefore.UtcDateTime && interruptedBefore is null)
                    continue;
                uploads.TryDelete(f.FullName);
                orphans++;
            }
        }

        if (stale.Count > 0 || orphans > 0)
            log.LogInformation("Úklid uploadů: {Stale} nedokončených příloh označeno jako selhané, {Orphans} dočasných souborů smazáno", stale.Count, orphans);
        return stale.Count + orphans;
    }
}
