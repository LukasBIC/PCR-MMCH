using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

public enum MmchResult { Ok, AlreadyDone, NotFound, Conflict, Invalid }

/// <summary>
/// Úkony MMCH nad přijatým případem: potvrzení převzetí, interní evidence (eSPIS, poznámka), druh přestupku a datum skartace.
/// Interní evidence je v samostatné tabulce mmch_case_info, údaje PČR se nikdy nemění.
/// </summary>
public class MmchCaseService(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time,
    Mail.OutboxService outbox, Mail.OutboxSignal outboxSignal)
{
    public const int EspisMaxLength = 100;
    public const int NoteMaxLength = 4000;
    /// <summary>Délka sloupce důvodu u starých změn roku skartace (do 0.9.x).</summary>
    public const int ShredYearReasonMaxLength = 500;
    public const int OffenseKindReasonMaxLength = 500;

    /// <summary>
    /// Potvrzení převzetí. Volitelně se zároveň uloží číslo eSPIS. Převzetí se jen zapíše (stav, kdo, kdy) a je vidět
    /// v detailu a auditu – PDF „Potvrzení o převzetí“ se od verze 0.10.0 negeneruje (starší zůstávají ke stažení).
    /// </summary>
    public async Task<MmchResult> ReceiveAsync(ClaimsPrincipal user, Guid caseId, string? espis = null, CancellationToken ct = default)
    {
        espis = Normalize(espis);
        if (espis?.Length > EspisMaxLength)
            return MmchResult.Invalid;
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return await DeniedAsync(caseId, "receive", ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
        db.ChangeTracker.Clear();
        var c = await db.Cases.Include(x => x.Handover).Include(x => x.MmchInfo).FirstAsync(x => x.Id == caseId, ct);
        if (c.Status != CaseStatus.Submitted || c.Handover is not { } h)
            return MmchResult.AlreadyDone;

        var now = time.GetUtcNow();
        var userId = CaseAccessService.UserId(user);
        if (espis is not null && c.MmchInfo?.EspisNumber != espis)
        {
            var info = c.MmchInfo;
            if (info is null)
            {
                info = new MmchCaseInfo { CaseId = c.Id };
                db.MmchCaseInfos.Add(info);
            }
            info.EspisNumber = espis;
            info.UpdatedAt = now.AddTicks(-(now.UtcTicks % 10));
            info.UpdatedById = userId;
            audit.Add(AuditService.Actions.MmchInfoUpdated, caseId: c.Id, detail: "změněno: eSPIS (při převzetí)");
        }

        c.Status = CaseStatus.Received;
        c.ReceivedAt = now;
        c.ReceivedById = userId;
        c.UpdatedAt = now;
        audit.Add(AuditService.Actions.CaseReceived, caseId: c.Id, target: h.Number);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return MmchResult.Ok;
    }

    /// <summary>
    /// Uloží interní evidenci. <paramref name="expectedVersion"/> = UpdatedAt (ticks) načtený do formuláře,
    /// 0 pro dosud neexistující záznam – souběžná změna jiným pracovníkem vrátí Conflict.
    /// Hodnoty se do auditu nezapisují (poznámka může obsahovat osobní údaje), jen názvy změněných polí.
    /// </summary>
    public async Task<MmchResult> SaveInfoAsync(ClaimsPrincipal user, Guid caseId, string? espis, string? note, long expectedVersion,
        CancellationToken ct = default)
    {
        espis = Normalize(espis);
        note = Normalize(note);
        if (espis?.Length > EspisMaxLength || note?.Length > NoteMaxLength)
            return MmchResult.Invalid;
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return await DeniedAsync(caseId, "mmch-info", ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
        db.ChangeTracker.Clear();
        var c = await db.Cases.Include(x => x.MmchInfo).FirstAsync(x => x.Id == caseId, ct);
        if (c.PurgedAt is not null)
            return MmchResult.Invalid;

        var info = c.MmchInfo;
        if ((info?.UpdatedAt.UtcTicks ?? 0) != expectedVersion)
            return MmchResult.Conflict;

        var changed = new List<string>();
        if ((info?.EspisNumber) != espis) changed.Add("eSPIS");
        if ((info?.Note) != note) changed.Add("poznámka");
        if (changed.Count == 0)
            return MmchResult.AlreadyDone;

        if (info is null)
        {
            info = new MmchCaseInfo { CaseId = c.Id };
            db.MmchCaseInfos.Add(info);
        }
        info.EspisNumber = espis;
        info.Note = note;
        var now = time.GetUtcNow();
        info.UpdatedAt = now.AddTicks(-(now.UtcTicks % 10)); // přesnost PostgreSQL (µs) = verze ve formuláři
        info.UpdatedById = CaseAccessService.UserId(user);
        audit.Add(AuditService.Actions.MmchInfoUpdated, caseId: c.Id, detail: "změněno: " + string.Join(", ", changed));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return MmchResult.Ok;
    }

    /// <summary>
    /// Změna data skartace pracovníkem MMCH: nové datum nejdříve zítra (místní datum), bez důvodu. Datum v předávacím
    /// protokolu a údaj pro PČR (<see cref="Case.InitialShredDate"/>) zůstávají. Stejná ochrana proti souběžné úpravě jako
    /// interní evidence (verze = UpdatedAt záznamu mmch_case_info). Historie (shred_year_changes) a audit: staré a nové
    /// datum; kdo a kdy je součástí záznamu i auditní události.
    /// </summary>
    public async Task<(MmchResult Result, string? Error)> ChangeShredDateAsync(ClaimsPrincipal user, Guid caseId, DateOnly? newDate,
        long expectedVersion, CancellationToken ct = default)
    {
        if (newDate is not { } date)
            return (MmchResult.Invalid, "Zvolte nové datum skartace.");
        if (CaseRules.ValidateShredDate(date, Infrastructure.AppTime.Today(time)) is { } err)
            return (MmchResult.Invalid, err);
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return (await DeniedAsync(caseId, "shred-date", ct), null);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
        db.ChangeTracker.Clear();
        var c = await db.Cases.Include(x => x.MmchInfo).Include(x => x.Handover).FirstAsync(x => x.Id == caseId, ct);
        if (c.PurgedAt is not null || c.ShredDate is not { } old)
            return (MmchResult.Invalid, "Datum skartace tohoto případu nelze měnit.");

        var info = c.MmchInfo;
        if ((info?.UpdatedAt.UtcTicks ?? 0) != expectedVersion)
            return (MmchResult.Conflict, null);
        if (old == date)
            return (MmchResult.AlreadyDone, null);

        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.UtcTicks % 10)); // přesnost PostgreSQL (µs) = verze ve formuláři
        var uid = CaseAccessService.UserId(user);
        if (info is null)
        {
            info = new MmchCaseInfo { CaseId = c.Id };
            db.MmchCaseInfos.Add(info);
        }
        c.ShredDate = date;
        info.UpdatedAt = now;
        info.UpdatedById = uid;
        db.ShredYearChanges.Add(new ShredYearChange
        {
            CaseId = c.Id, OldYear = old.Year, NewYear = date.Year, OldDate = old, NewDate = date, ChangedAt = now, ChangedById = uid,
        });
        // cases.updated_at se záměrně nemění – PČR změnu nevidí ani nepřímo (řazení svých případů).
        audit.Add(AuditService.Actions.ShredDateChanged, caseId: c.Id, target: c.Handover?.Number,
            detail: $"datum skartace {Infrastructure.AppTime.FormatDate(old)} → {Infrastructure.AppTime.FormatDate(date)}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (MmchResult.Ok, null);
    }

    /// <summary>
    /// Zařazení („Neurčeno“ → druh) nebo oprava druhu přestupku (dopravní ↔ obecný a ostatní). Údaj PČR v případu i snímku zůstává,
    /// platný druh je v mmch_case_info, historie v offense_kind_changes (aplikace smí jen přidávat), audit.
    /// Zařadit „Neurčeno“ smí kdokoli z MMCH, kdo případ vidí (má skupinu); opravit jen člen skupiny, kam případ právě
    /// patří – a to s povinným důvodem. Případ tím přejde do druhé skupiny (uživatel bez ní ho přestane vidět).
    /// </summary>
    public async Task<(MmchResult Result, string? Error)> ChangeOffenseKindAsync(ClaimsPrincipal user, Guid caseId, OffenseKind? newKind,
        string? reason, long expectedVersion, CancellationToken ct = default)
    {
        reason = Normalize(reason);
        if (newKind is not (OffenseKind.Traffic or OffenseKind.General))
            return (MmchResult.Invalid, $"Zvolte druh přestupku (dopravní / {Infrastructure.CaseDisplay.GeneralLabel.ToLower(Infrastructure.AppTime.Culture)}).");
        if (reason?.Length > OffenseKindReasonMaxLength)
            return (MmchResult.Invalid, $"Důvod může mít nejvýše {OffenseKindReasonMaxLength} znaků.");
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return (await DeniedAsync(caseId, "offense-kind", ct), null);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
        db.ChangeTracker.Clear();
        var c = await db.Cases.Include(x => x.MmchInfo).Include(x => x.Handover).FirstAsync(x => x.Id == caseId, ct);
        if (c.PurgedAt is not null)
            return (MmchResult.Invalid, "Případ byl skartován, druh přestupku nelze měnit.");

        var info = c.MmchInfo;
        if ((info?.UpdatedAt.UtcTicks ?? 0) != expectedVersion)
            return (MmchResult.Conflict, null);
        var old = c.EffectiveOffenseKind;
        if (old == newKind)
            return (MmchResult.AlreadyDone, null);

        var uid = CaseAccessService.UserId(user);
        var groups = await db.Users.Where(u => u.Id == uid).Select(u => u.MmchGroups).FirstAsync(ct);
        if (old != OffenseKind.Unspecified)
        {
            // Oprava: jen člen skupiny, kam případ patří (pod zámkem – druh se mohl mezitím změnit).
            if (!groups.HasFlag(CaseAccessService.GroupOf(old)))
            {
                await tx.RollbackAsync(ct);
                return (await DeniedAsync(caseId, "offense-kind", ct), null);
            }
            if (reason is null)
                return (MmchResult.Invalid, "Uveďte důvod opravy druhu přestupku.");
        }
        else if (groups == MmchGroups.None)
        {
            await tx.RollbackAsync(ct);
            return (await DeniedAsync(caseId, "offense-kind", ct), null);
        }

        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.UtcTicks % 10)); // přesnost PostgreSQL (µs) = verze ve formuláři
        if (info is null)
        {
            info = new MmchCaseInfo { CaseId = c.Id };
            db.MmchCaseInfos.Add(info);
        }
        info.OffenseKindOverride = newKind;
        info.UpdatedAt = now;
        info.UpdatedById = uid;
        db.OffenseKindChanges.Add(new OffenseKindChange { CaseId = c.Id, OldKind = old, NewKind = newKind.Value, Reason = reason, ChangedAt = now, ChangedById = uid });
        audit.Add(AuditService.Actions.OffenseKindChanged, caseId: c.Id, target: c.Handover?.Number,
            detail: $"druh {Infrastructure.CaseDisplay.KindLabel(old)} → {Infrastructure.CaseDisplay.KindLabel(newKind.Value)}" + (reason is null ? "" : $"; důvod: {reason}"));
        // Avízo nové skupině (kdo už avízo k případu má, nedostane další) – ve stejné transakci jako změna druhu.
        var queued = 0;
        if (c.Handover is { } h)
        {
            var files = await db.Attachments.CountAsync(a => a.CaseId == c.Id && a.Status == AttachmentStatus.Complete, ct);
            queued = await outbox.EnqueueHandoverNoticesAsync(c.Id, h.Number, h.SubmittedAt, files, newKind.Value, reassigned: true, ct: ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (queued > 0) outboxSignal.Notify();
        return (MmchResult.Ok, null);
    }

    private async Task<MmchResult> DeniedAsync(Guid caseId, string target, CancellationToken ct)
    {
        await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: caseId, target: target, success: false, ct: ct);
        return MmchResult.NotFound;
    }

    private static string? Normalize(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Replace("\r\n", "\n");
}
