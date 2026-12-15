using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Services.Admin;

public enum RetentionState { NotYet, Candidate, Held, Purged, NotTransferred }

public enum PurgeResult { Purged, Disabled, NotEligible, NotFound }

/// <summary>
/// Skartace podle roku skartace. PRAVIDLO NENÍ SCHVÁLENO (docs/OTEVRENE_OTAZKY.md, bod 3), proto:
/// kandidáti se jen vypisují (dry-run), výmaz je za přepínači Retention:ManualPurgeEnabled / AutoPurgeEnabled
/// (výchozí false). Výmaz odstraní soubory a osobní údaje, ponechá technický záznam o předání a audit.
/// Zálohy se výmazem v aplikaci nemažou (docs/BACKUP_RESTORE.md).
/// </summary>
public class RetentionService(AppDbContext db, AuditService audit, IOptions<RetentionOptions> options,
    IOptions<StorageOptions> storage, TimeProvider time, ILogger<RetentionService> log)
{
    public const string Erased = "[vymazáno]";
    public const int HoldReasonMax = 1000;
    private RetentionOptions O => options.Value;

    /// <summary>Poslední rok skartace, který už je k výmazu (podle Retention:EligibleFrom).</summary>
    public int EligibleUpToYear()
    {
        var year = AppTime.CurrentYear(time);
        return string.Equals(O.EligibleFrom, "StartOfShredYear", StringComparison.OrdinalIgnoreCase) ? year : year - 1;
    }

    /// <summary>Případy, které by výmaz zasáhl (bez pozastavených a již vymazaných).</summary>
    public IQueryable<Case> Candidates()
    {
        var upTo = EligibleUpToYear();
        // Platný rok: úprava MMCH (mmch_case_info.shred_year_override), jinak rok od PČR.
        var q = db.Cases.Where(c => c.PurgedAt == null && !c.RetentionHold
            && (c.MmchInfo != null && c.MmchInfo.ShredYearOverride != null ? c.MmchInfo.ShredYearOverride.Value : c.ShredYear) <= upTo);
        return O.IncludeNotReceived
            ? q.Where(c => c.Status != CaseStatus.Draft)
            : q.Where(c => c.Status == CaseStatus.Received);
    }

    public RetentionState StateOf(Case c)
    {
        if (c.PurgedAt is not null) return RetentionState.Purged;
        if (c.Status == CaseStatus.Draft) return RetentionState.NotTransferred;
        if (c.RetentionHold) return RetentionState.Held;
        if (c.EffectiveShredYear > EligibleUpToYear()) return RetentionState.NotYet; // vyžaduje načtené MmchInfo
        if (c.Status == CaseStatus.Submitted && !O.IncludeNotReceived) return RetentionState.NotYet;
        return RetentionState.Candidate;
    }

    public async Task<bool> SetHoldAsync(Guid caseId, bool hold, string? reason)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (hold && reason is null) return false;
        if (reason?.Length > HoldReasonMax) return false;

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE");
        var c = await db.Cases.Include(x => x.Handover).FirstOrDefaultAsync(x => x.Id == caseId);
        if (c is null || c.Status == CaseStatus.Draft || c.PurgedAt is not null) return false;
        c.RetentionHold = hold;
        c.RetentionHoldReason = hold ? reason : null;
        // Důvod se do auditu nepíše (volný text), jen změna stavu.
        audit.Add(AuditService.Actions.RetentionHoldChanged, caseId: c.Id, target: c.Handover?.Number ?? c.CaseNumber,
            detail: hold ? "pozastaveno" : "pozastavení zrušeno");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return true;
    }

    /// <summary>Ruční výmaz jednoho případu (jen při Retention:ManualPurgeEnabled).</summary>
    public Task<PurgeResult> PurgeManuallyAsync(ClaimsPrincipal actor, Guid caseId) =>
        O.ManualPurgeEnabled ? PurgeAsync(caseId, "ručně") : Task.FromResult(PurgeResult.Disabled);

    /// <summary>Automatický výmaz všech kandidátů (jen při Retention:AutoPurgeEnabled). Vrací počet vymazaných.</summary>
    public async Task<int> PurgeAllCandidatesAsync(CancellationToken ct = default)
    {
        if (!O.AutoPurgeEnabled) return 0;
        var ids = await Candidates().Select(c => c.Id).ToListAsync(ct);
        var n = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (await PurgeAsync(id, "automaticky") == PurgeResult.Purged) n++;
        }
        return n;
    }

    private async Task<PurgeResult> PurgeAsync(Guid caseId, string mode)
    {
        var files = new List<string>();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE");
            db.ChangeTracker.Clear();
            var c = await db.Cases.Include(x => x.Attachments).Include(x => x.Handover).Include(x => x.MmchInfo)
                .FirstOrDefaultAsync(x => x.Id == caseId);
            if (c is null) return PurgeResult.NotFound;
            // Kontrola pod zámkem – mezitím mohlo přibýt pozastavení.
            if (StateOf(c) != RetentionState.Candidate) return PurgeResult.NotEligible;

            var root = storage.Value.Root;
            foreach (var a in c.Attachments)
            {
                if (a.StorageKey.Length > 0) files.Add(Path.Combine(root, a.StorageKey));
                a.OriginalFileName = Erased + Path.GetExtension(a.OriginalFileName);
                a.FailureReason = null;
                a.RecordingSource = null;
                a.Note = null;
            }
            var totalBytes = c.Attachments.Where(a => a.Status == AttachmentStatus.Complete).Sum(a => a.SizeBytes);
            c.Title = Erased;
            c.OffenderInfo = Erased;
            c.Description = null;
            c.RetentionHoldReason = null;
            if (c.MmchInfo is { } info) info.Note = null;
            if (c.Handover is { } h)
            {
                if (h.ProtocolStorageKey.Length > 0) files.Add(Path.Combine(root, h.ProtocolStorageKey));
                h.ProtocolStorageKey = "";
                // Potvrzení o převzetí: soubor pryč, otisk (ReceiptSha256) zůstává jako technický záznam.
                if (!string.IsNullOrEmpty(h.ReceiptStorageKey)) files.Add(Path.Combine(root, h.ReceiptStorageKey));
                h.ReceiptStorageKey = null;
                h.SnapshotJson = Scrub(h.SnapshotJson);
            }
            var now = time.GetUtcNow();
            c.PurgedAt = now;
            c.UpdatedAt = now;
            audit.Add(AuditService.Actions.RetentionPurged, caseId: c.Id, target: c.Handover?.Number ?? c.CaseNumber,
                detail: $"{mode}; souborů={files.Count}; bytes={totalBytes}; rok skartace={c.EffectiveShredYear}");
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        // Soubory až po potvrzení transakce; chyba mazání se loguje (soubor bez záznamu najde kontrola úložiště).
        foreach (var f in files)
        {
            try { if (File.Exists(f)) File.Delete(f); }
            catch (Exception ex) { log.LogError("Skartace: soubor {File} se nepodařilo smazat: {Error}", Path.GetFileName(f), ex.Message); }
        }
        return PurgeResult.Purged;
    }

    /// <summary>
    /// Snímek bez osobních údajů: zůstane číslo předání, strany, čas, počty, velikosti a otisky.
    /// Pracuje s JSON uzly, takže zvládne i starší nebo neúplné verze snímku.
    /// </summary>
    public static string Scrub(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return json;
        var root = JsonNode.Parse(json) as JsonObject;
        if (root is null) return "{}";
        if (root["case"] is JsonObject c)
        {
            c["title"] = Erased;
            c["offenderInfo"] = Erased;
            c["description"] = null;
        }
        if (root["attachments"] is JsonArray atts)
            foreach (var a in atts.OfType<JsonObject>())
            {
                a["originalFileName"] = Erased + Path.GetExtension(a["originalFileName"]?.GetValue<string>() ?? "");
                if (a.ContainsKey("recordingSource")) a["recordingSource"] = null;
                if (a.ContainsKey("note")) a["note"] = null;
            }
        root["purged"] = true;
        return root.ToJsonString(HandoverSnapshot.Json);
    }
}

/// <summary>Denní automatická skartace – běží jen při Retention:AutoPurgeEnabled=true.</summary>
public class RetentionWorker(IServiceScopeFactory scopes, IOptions<RetentionOptions> options, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.AutoPurgeEnabled)
            return;
        log.LogWarning("Automatická skartace je ZAPNUTA (Retention:AutoPurgeEnabled=true)");
        // Ne hned po startu – při nasazení je čas zkontrolovat konfiguraci a případně ji vrátit.
        try { await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!(await db.Database.GetPendingMigrationsAsync(stoppingToken)).Any())
                {
                    var n = await scope.ServiceProvider.GetRequiredService<RetentionService>().PurgeAllCandidatesAsync(stoppingToken);
                    if (n > 0) log.LogInformation("Automatická skartace: vymazáno {Count} případů", n);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Automatická skartace selhala: {Error}", ex.Message);
            }
            try { await Task.Delay(TimeSpan.FromHours(24), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
