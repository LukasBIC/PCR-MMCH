using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Mail;

namespace PcrMmch.Web.Services.Admin;

/// <summary>Stav případu vůči skartaci.</summary>
public enum RetentionState
{
    /// <summary>Rozpracovaný (neodeslaný) – skartace se ho netýká.</summary>
    NotTransferred,
    /// <summary>Termín je dál než za <see cref="ShredOptions.WarnDays"/> dní.</summary>
    NotYet,
    /// <summary>Termín do <see cref="ShredOptions.WarnDays"/> dní.</summary>
    Upcoming,
    /// <summary>Po termínu, převzato, nepozastaveno – nejbližší běh úlohy případ vymaže.</summary>
    Due,
    /// <summary>Skartace pozastavena (blokuje výmaz).</summary>
    Held,
    /// <summary>Po termínu, ale MMCH dosud nepřevzalo – výmaz se neprovede.</summary>
    NotReceived,
}

/// <summary>
/// Skartace (od 0.9.1): datum skartace = den a měsíc odeslání na MMCH v (platném) roce skartace (<see cref="Case.ShredDate"/>).
/// Výmaz provádí jen <see cref="ShredJob"/> (denní úloha) – žádný uživatel nemá tlačítko pro výmaz. Tato služba dává
/// dotazy pro přehledy a pozastavení skartace.
/// </summary>
public class RetentionService(AppDbContext db, AuditService audit, IOptions<ShredOptions> options, TimeProvider time)
{
    public const int HoldReasonMax = 1000;
    public ShredOptions Options => options.Value;
    public DateOnly Today => AppTime.Today(time);
    public DateOnly WarnUntil => Today.AddDays(Options.WarnDays);

    /// <summary>Odeslané případy po termínu skartace (včetně pozastavených a nepřevzatých).</summary>
    public IQueryable<Case> Due() => Due(db.Cases);

    public IQueryable<Case> Due(IQueryable<Case> q)
    {
        var today = Today;
        return q.Where(c => c.Status != CaseStatus.Draft && c.ShredDate != null && c.ShredDate <= today);
    }

    /// <summary>Odeslané případy po termínu nebo s termínem do <see cref="ShredOptions.WarnDays"/> dní.</summary>
    public IQueryable<Case> DueOrUpcoming(IQueryable<Case> q)
    {
        var until = WarnUntil;
        return q.Where(c => c.Status != CaseStatus.Draft && c.ShredDate != null && c.ShredDate <= until);
    }

    /// <summary>Případy, které nejbližší běh úlohy vymaže (po termínu, převzaté, nepozastavené).</summary>
    public IQueryable<Case> Deletable() => Due().Where(c => c.Status == CaseStatus.Received && !c.RetentionHold);

    public RetentionState StateOf(CaseStatus status, bool hold, DateOnly? shredDate)
    {
        if (status == CaseStatus.Draft || shredDate is null) return RetentionState.NotTransferred;
        if (shredDate > Today) return hold ? RetentionState.Held : shredDate <= WarnUntil ? RetentionState.Upcoming : RetentionState.NotYet;
        if (hold) return RetentionState.Held;
        return status == CaseStatus.Received ? RetentionState.Due : RetentionState.NotReceived;
    }

    public static (string Text, string Css) StateTag(RetentionState s) => s switch
    {
        RetentionState.Due => ("Po termínu – bude vymazáno", "red"),
        RetentionState.NotReceived => ("Nepřevzato – výmaz se neprovede", "red"),
        RetentionState.Held => ("Skartace pozastavena", "blue"),
        RetentionState.Upcoming => ("Blíží se termín", "amber"),
        RetentionState.NotYet => ("Lhůta neuplynula", "gray"),
        _ => ("Neodesláno", "gray"),
    };

    public async Task<bool> SetHoldAsync(Guid caseId, bool hold, string? reason)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (hold && reason is null) return false;
        if (reason?.Length > HoldReasonMax) return false;

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE");
        var c = await db.Cases.Include(x => x.Handover).FirstOrDefaultAsync(x => x.Id == caseId);
        if (c is null || c.Status == CaseStatus.Draft) return false;
        c.RetentionHold = hold;
        c.RetentionHoldReason = hold ? reason : null;
        // Důvod se do auditu nepíše (volný text), jen změna stavu.
        audit.Add(AuditService.Actions.RetentionHoldChanged, caseId: c.Id, target: c.Handover?.Number ?? c.CaseNumber,
            detail: hold ? "pozastaveno" : "pozastavení zrušeno");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return true;
    }
}

/// <summary>Režim skartační úlohy pro přehledy.</summary>
public enum ShredMode { DryRun, Enabled, MissingRole }

/// <summary>
/// Skartační úloha: vymaže celý případ (videa, protokol, potvrzení, snímek, evidenci MMCH, historii, frontu avíz
/// a záznam případu) v DB i na disku. Maže pod samostatnou DB rolí (Database:ShredRole) – jen ta smí podle grantů
/// a triggerů mazat odeslané případy a předání. Zůstane jen auditní záznam „Skartace provedena“ bez osobních údajů.
/// Bez Shred:Enabled (SHRED_ENABLED) nebo bez skartační role běží jako dry-run: jen výpis do logu.
/// </summary>
public class ShredJob(AppDbContext db, RetentionService retention, OutboxService outbox, IOptions<ShredOptions> options,
    IOptions<DatabaseOptions> dbOptions, IConfiguration cfg, IOptions<StorageOptions> storage, TimeProvider time, ILogger<ShredJob> log)
{
    public const string SystemUser = "systém (skartace)";
    private ShredOptions O => options.Value;

    /// <summary>Jeden účet DB (vývoj, testy): výmaz se pozná podle nastavení relace; v produkci podle role.</summary>
    private bool SingleAccount => string.IsNullOrWhiteSpace(dbOptions.Value.AppRole);

    /// <summary>Připojení skartační role; null = role není nastavená (chybí heslo).</summary>
    public string? ShredConnectionString()
    {
        var def = cfg.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(def)) return null;
        if (SingleAccount) return def;
        var d = dbOptions.Value;
        if (string.IsNullOrEmpty(d.ShredRolePassword) || !DatabaseRoles.IsValidRoleName(d.ShredRole)) return null;
        return new NpgsqlConnectionStringBuilder(def) { Username = d.ShredRole, Password = d.ShredRolePassword }.ToString();
    }

    public static string ModeText(ShredMode m) => m switch
    {
        ShredMode.Enabled => "Zapnuto – úloha maže",
        ShredMode.MissingRole => "Zapnuto, ale chybí skartační DB role – nic se nemaže",
        _ => "Dry-run – jen výpis do logu",
    };

    public ShredMode Mode => !O.Enabled ? ShredMode.DryRun : ShredConnectionString() is null ? ShredMode.MissingRole : ShredMode.Enabled;

    public async Task<ShredRun> RunAsync(CancellationToken ct = default)
    {
        var run = new ShredRun { StartedAt = time.GetUtcNow() };
        var mode = Mode;
        run.DryRun = mode != ShredMode.Enabled;
        try
        {
            var due = await retention.Due().AsNoTracking()
                .Select(c => new { c.Id, c.Status, c.RetentionHold, Number = c.Handover != null ? c.Handover.Number : c.CaseNumber })
                .ToListAsync(ct);
            run.Due = due.Count;
            run.Held = due.Count(x => x.RetentionHold);
            var notReceived = due.Where(x => !x.RetentionHold && x.Status != CaseStatus.Received).ToList();
            run.BlockedNotReceived = notReceived.Count;
            var deletable = due.Where(x => !x.RetentionHold && x.Status == CaseStatus.Received).ToList();

            if (notReceived.Count > 0)
                log.LogWarning("Skartace: po termínu, ale MMCH dosud nepřevzalo ({Count}) – výmaz se neprovede: {Numbers}",
                    notReceived.Count, string.Join(", ", notReceived.Select(x => x.Number)));

            if (run.DryRun)
            {
                if (mode == ShredMode.MissingRole)
                    log.LogError("Skartace je zapnutá (SHRED_ENABLED=true), ale chybí skartační DB role (SHRED_DB_PASSWORD) – nic se nemaže.");
                log.LogInformation("Skartace (dry-run, nic se nemaže): po termínu {Due}, vymazalo by se {Count}: {Numbers}; pozastaveno {Held}; nepřevzato {Blocked}.",
                    run.Due, deletable.Count, deletable.Count == 0 ? "—" : string.Join(", ", deletable.Select(x => x.Number)), run.Held, run.BlockedNotReceived);
            }
            else
            {
                var cs = ShredConnectionString()!;
                foreach (var c in deletable)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (await DeleteCaseAsync(cs, c.Id, ct)) run.Deleted++;
                    }
                    catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
                    {
                        run.Failed++;
                        log.LogError("Skartace případu {Number} selhala: {Error}", c.Number, ex.Message);
                    }
                }
                log.LogInformation("Skartace: vymazáno {Deleted} z {Count} případů po termínu (pozastaveno {Held}, nepřevzato {Blocked}, chyba {Failed}).",
                    run.Deleted, run.Due, run.Held, run.BlockedNotReceived, run.Failed);
            }

            run.DigestQueued = await QueueDigestIfDueAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var msg = $"{ex.GetType().Name}: {ex.Message}";
            run.Error = msg.Length > 2000 ? msg[..2000] : msg;
            log.LogError("Skartační úloha selhala: {Error}", ex.Message);
        }
        run.FinishedAt = time.GetUtcNow();
        db.ChangeTracker.Clear();
        db.ShredRuns.Add(run);
        await db.SaveChangesAsync(CancellationToken.None);
        return run;
    }

    /// <summary>
    /// Výmaz jednoho případu v jedné transakci pod skartační rolí. Podmínky se ověřují znovu pod zámkem řádku
    /// (mezitím mohlo přibýt pozastavení nebo změna data skartace). Soubory se mažou až po potvrzení transakce.
    /// </summary>
    private async Task<bool> DeleteCaseAsync(string cs, Guid id, CancellationToken ct)
    {
        var today = retention.Today;
        return await DeleteCaseCoreAsync(cs, id,
            "c.status = 2 AND NOT c.retention_hold AND c.shred_date <= @today", p => p.AddWithValue("today", today),
            SystemUser, AuditService.Actions.RetentionPurged,
            d => $"Skartace provedena; číslo předání {d.Number}; ČJ {d.CaseNumber}; druh {CaseDisplay.KindLabel((OffenseKind)d.Kind)}; " +
                 $"odesláno {AppTime.FormatDate(d.SubmittedAt)}; datum skartace {AppTime.FormatDate(d.ShredDate)}; souborů {d.Files}", ct) is not null;
    }

    public const string TestPurgeUser = "správce serveru (purge-test-cases)";

    /// <summary>
    /// Jednorázové odstranění testovacího případu (příkaz purge-test-cases): stejná cesta jako skartace – skartační role,
    /// jedna transakce, soubory po potvrzení – ale bez podmínek skartace (stav, pozastavení, datum). Případ musí mít
    /// předání (vybírá se podle čísla předání). Vrací počet smazaných souborů, null = případ už neexistuje.
    /// </summary>
    public Task<PurgedCase?> PurgeTestCaseAsync(Guid id, CancellationToken ct = default)
    {
        var cs = ShredConnectionString() ?? throw new InvalidOperationException("Chybí skartační DB role (SHRED_DB_PASSWORD).");
        return DeleteCaseCoreAsync(cs, id, "TRUE", _ => { }, TestPurgeUser, AuditService.Actions.TestCasePurged,
            d => $"Odstranění testovacího případu; číslo předání {d.Number}; ČJ {d.CaseNumber}; " +
                 $"odesláno {AppTime.FormatDate(d.SubmittedAt)}; souborů {d.Files}", ct);
    }

    public sealed record PurgedCase(string Number, string CaseNumber, int Kind, DateTimeOffset SubmittedAt, DateOnly? ShredDate, int Files, int FileErrors);

    private async Task<PurgedCase?> DeleteCaseCoreAsync(string cs, Guid id, string condition, Action<NpgsqlParameterCollection> conditionParams,
        string auditUser, string auditAction, Func<PurgedCase, string> auditDetail, CancellationToken ct)
    {
        var files = new List<string>();
        PurgedCase d;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            async Task<int> Exec(string sql)
            {
                await using var cmd = new NpgsqlCommand(sql, conn, tx);
                cmd.Parameters.AddWithValue("id", id);
                return await cmd.ExecuteNonQueryAsync(ct);
            }
            if (SingleAccount)
                await Exec("SELECT set_config('pcrmmch.shred_job', 'on', true) WHERE @id IS NOT NULL");

            await using (var cmd = new NpgsqlCommand($"""
                SELECT h.number, c.case_number, COALESCE(mi.offense_kind_override, c.offense_kind), h.submitted_at, c.shred_date,
                       h.protocol_storage_key, h.receipt_storage_key
                FROM cases c
                JOIN handovers h ON h.case_id = c.id
                LEFT JOIN mmch_case_info mi ON mi.case_id = c.id
                WHERE c.id = @id AND {condition}
                FOR UPDATE OF c
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                conditionParams(cmd.Parameters);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return null;
                d = new PurgedCase(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetFieldValue<DateTimeOffset>(3),
                    r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), 0, 0);
                if (!r.IsDBNull(5) && r.GetString(5).Length > 0) files.Add(r.GetString(5));
                if (!r.IsDBNull(6) && r.GetString(6).Length > 0) files.Add(r.GetString(6));
            }
            await using (var cmd = new NpgsqlCommand("SELECT storage_key FROM attachments WHERE case_id = @id", conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    if (!r.IsDBNull(0) && r.GetString(0).Length > 0)
                    {
                        files.Add(r.GetString(0));
                        // Zavirovaný soubor v karanténě má vedle sebe popis (.json) – maže se s ním.
                        if (r.GetString(0).StartsWith("quarantine/", StringComparison.Ordinal)) files.Add(r.GetString(0) + ".json");
                    }
            }
            d = d with { Files = files.Count };

            foreach (var table in new[] { "case_offenders", "attachments", "mmch_case_info", "shred_year_changes", "offense_kind_changes", "outbox_emails", "handovers" })
                await Exec($"DELETE FROM {table} WHERE case_id = @id");
            if (await Exec("DELETE FROM cases WHERE id = @id") != 1)
                throw new InvalidOperationException("Záznam případu se nepodařilo smazat.");

            // Jediná stopa: audit bez osobních údajů (číslo předání, ČJ, druh, data, počet souborů).
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO audit_events (at, user_id, user_name, action, case_id, target, detail, ip_address, success)
                VALUES (@at, NULL, @user, @action, @id, @target, @detail, NULL, TRUE)
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("at", time.GetUtcNow());
                cmd.Parameters.AddWithValue("user", auditUser);
                cmd.Parameters.AddWithValue("action", auditAction);
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("target", d.Number);
                cmd.Parameters.AddWithValue("detail", auditDetail(d));
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }

        // Soubory až po potvrzení transakce; chyba mazání se loguje (soubor bez záznamu najde verify-storage).
        var root = Path.GetFullPath(storage.Value.Root);
        var errors = 0;
        foreach (var key in files)
        {
            var path = Path.GetFullPath(Path.Combine(root, key));
            if (!path.StartsWith(root, StringComparison.Ordinal)) { errors++; continue; }
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors++;
                log.LogError("Výmaz případu {Number}: soubor {File} se nepodařilo smazat: {Error}", d.Number, Path.GetFileName(path), ex.Message);
            }
        }
        return d with { FileErrors = errors };
    }

    /// <summary>Týdenní souhrn pro MMCH: jednou za týden (Shred:DigestDay), jen když je co hlásit.</summary>
    private async Task<bool> QueueDigestIfDueAsync(CancellationToken ct)
    {
        if (!O.DigestEnabled || AppTime.ToLocal(time.GetUtcNow()).DayOfWeek != O.DigestDay) return false;
        var since = time.GetUtcNow().AddDays(-6);
        if (await db.ShredRuns.AnyAsync(r => r.DigestQueued && r.StartedAt >= since, ct)) return false;
        var items = await retention.DueOrUpcoming(db.Cases).AsNoTracking()
            .OrderBy(c => c.ShredDate)
            .Select(c => new ShredDigestItem(c.Handover != null ? c.Handover.Number : c.CaseNumber,
                c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind,
                c.ShredDate!.Value, c.Status, c.RetentionHold))
            .ToListAsync(ct);
        if (items.Count == 0) return false;
        await outbox.EnqueueShredDigestAsync(items, retention.Today, O.WarnDays, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Položka týdenního souhrnu – bez osobních údajů (číslo předání, druh, datum, stav).</summary>
public record ShredDigestItem(string Number, OffenseKind Kind, DateOnly ShredDate, CaseStatus Status, bool Hold);

/// <summary>Denní spuštění skartační úlohy v Shred:RunAt (místní čas).</summary>
public class ShredWorker(IServiceScopeFactory scopes, IOptions<ShredOptions> options, TimeProvider time, ILogger<ShredWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (!o.BackgroundJob) return;
        log.LogInformation("Skartační úloha: denně v {RunAt}, režim {Mode}.", o.RunAtTime.ToString("HH:mm"),
            o.Enabled ? "výmaz zapnut (SHRED_ENABLED=true)" : "dry-run (jen výpis do logu)");
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(UntilNextRun(time.GetUtcNow(), o.RunAtTime), time, stoppingToken); }
            catch (OperationCanceledException) { break; }
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if ((await db.Database.GetPendingMigrationsAsync(stoppingToken)).Any())
                {
                    log.LogWarning("Skartace přeskočena: databáze čeká na migrace.");
                    continue;
                }
                await scope.ServiceProvider.GetRequiredService<ShredJob>().RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Skartační úloha selhala: {Error}", ex.Message);
            }
        }
    }

    /// <summary>Doba do nejbližšího místního času <paramref name="at"/> (nejméně minuta – ať neběží dvakrát po sobě).</summary>
    public static TimeSpan UntilNextRun(DateTimeOffset nowUtc, TimeOnly at)
    {
        var local = AppTime.ToLocal(nowUtc);
        var target = DateOnly.FromDateTime(local.DateTime).ToDateTime(at);
        if (target <= local.DateTime.AddMinutes(1)) target = target.AddDays(1);
        var targetUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(target, DateTimeKind.Unspecified), AppTime.Zone);
        return targetUtc - nowUtc.UtcDateTime;
    }
}
