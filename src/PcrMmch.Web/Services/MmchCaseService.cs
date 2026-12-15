using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Handovers;

namespace PcrMmch.Web.Services;

public enum MmchResult { Ok, AlreadyDone, NotFound, Conflict, Invalid }

/// <summary>
/// Úkony MMCH nad přijatým případem: potvrzení převzetí a interní evidence (eSPIS, poznámka).
/// Interní evidence je v samostatné tabulce mmch_case_info, údaje PČR se nikdy nemění.
/// </summary>
public class MmchCaseService(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time,
    IOptions<BrandingOptions> branding, IOptions<StorageOptions> storage, Mail.OutboxService outbox, ILogger<MmchCaseService> log,
    Handovers.SealService seal)
{
    private const UnixFileMode ReadOnly0440 = UnixFileMode.UserRead | UnixFileMode.GroupRead;

    public const int EspisMaxLength = 100;
    public const int NoteMaxLength = 4000;
    public const int ShredYearReasonMaxLength = 500;
    public const int OffenseKindReasonMaxLength = 500;

    /// <summary>
    /// Potvrzení převzetí. Volitelně se zároveň uloží číslo eSPIS (uvede se v potvrzení). V téže transakci vznikne
    /// PDF „Potvrzení o převzetí“ (dočasný soubor → atomický přesun → jen pro čtení) a jeho SHA-256 se zapíše k předání.
    /// </summary>
    public async Task<MmchResult> ReceiveAsync(ClaimsPrincipal user, Guid caseId, string? espis = null, CancellationToken ct = default)
    {
        espis = Normalize(espis);
        if (espis?.Length > EspisMaxLength)
            return MmchResult.Invalid;
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return await DeniedAsync(caseId, "receive", ct);

        string? receiptPath = null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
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

            // Potvrzení o převzetí (PDF) – ze snímku předání, bez osobních údajů přestupce.
            var receiver = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
            var snap = HandoverSnapshot.FromJson(h.SnapshotJson);
            var b = branding.Value;
            var data = new ReceiptData(h.Number, snap.Case.CaseNumber, snap.Sender, snap.Recipient,
                h.SubmittedAt, now, receiver.FullName, receiver.UserName ?? "", c.MmchInfo?.EspisNumber ?? espis,
                h.ProtocolSha256, snap.Attachments.Count, snap.TotalBytes, outbox.HandoverShortUrlOrNull(h.Number));
            var pdf = await seal.ProduceAsync(stamp => ReceiptPdf.RenderSealable(data, b, AppVersion.Display, b.PdfLogoFile(), stamp),
                $"Potvrzení o převzetí {h.Number}", ct);
            var key = $"receipts/{h.Id:N}.pdf";
            receiptPath = Path.Combine(storage.Value.Root, key);
            Directory.CreateDirectory(Path.GetDirectoryName(receiptPath)!);
            var temp = Path.Combine(storage.Value.TempDir, $"{h.Id:N}.receipt.part");
            await File.WriteAllBytesAsync(temp, pdf, ct);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, ReadOnly0440);
            File.Move(temp, receiptPath, overwrite: false);
            h.ReceiptStorageKey = key;
            h.ReceiptSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pdf));
            h.ReceiptCreatedAt = now;
            audit.Add(AuditService.Actions.ReceiptCreated, caseId: c.Id, target: h.Number, detail: $"sha256={h.ReceiptSha256}");

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            receiptPath = null; // potvrzeno – soubor zůstává
            return MmchResult.Ok;
        }
        finally
        {
            if (receiptPath is not null && File.Exists(receiptPath))
            {
                try { File.Delete(receiptPath); }
                catch (IOException ex) { log.LogError("Potvrzení o převzetí bez záznamu se nepodařilo smazat: {Error}", ex.Message); }
            }
        }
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
    /// Změna platného roku skartace MMCH (S důvodem). Rok PČR v cases a ve snímku předání zůstává.
    /// Stejná ochrana proti souběžné úpravě jako interní evidence (verze = UpdatedAt záznamu mmch_case_info).
    /// Audit: starý a nový rok a důvod; uživatel a čas jsou součástí auditní události.
    /// </summary>
    public async Task<(MmchResult Result, string? Error)> ChangeShredYearAsync(ClaimsPrincipal user, Guid caseId, int? newYear, string? reason,
        long expectedVersion, CancellationToken ct = default)
    {
        reason = Normalize(reason);
        if (newYear is not { } year)
            return (MmchResult.Invalid, "Zadejte nový rok skartace.");
        if (CaseRules.ValidateShredYear(year, Infrastructure.AppTime.CurrentYear(time), CaseRules.MmchMaxYearsAhead) is { } err)
            return (MmchResult.Invalid, err);
        if (reason is null)
            return (MmchResult.Invalid, "Uveďte důvod změny roku skartace.");
        if (reason.Length > ShredYearReasonMaxLength)
            return (MmchResult.Invalid, $"Důvod může mít nejvýše {ShredYearReasonMaxLength} znaků.");
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return (await DeniedAsync(caseId, "shred-year", ct), null);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
        db.ChangeTracker.Clear();
        var c = await db.Cases.Include(x => x.MmchInfo).Include(x => x.Handover).FirstAsync(x => x.Id == caseId, ct);
        if (c.PurgedAt is not null)
            return (MmchResult.Invalid, "Případ byl skartován, rok skartace nelze měnit.");

        var info = c.MmchInfo;
        if ((info?.UpdatedAt.UtcTicks ?? 0) != expectedVersion)
            return (MmchResult.Conflict, null);
        var old = c.EffectiveShredYear;
        if (old == year)
            return (MmchResult.AlreadyDone, null);

        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.UtcTicks % 10)); // přesnost PostgreSQL (µs) = verze ve formuláři
        var uid = CaseAccessService.UserId(user);
        if (info is null)
        {
            info = new MmchCaseInfo { CaseId = c.Id };
            db.MmchCaseInfos.Add(info);
        }
        info.ShredYearOverride = year;
        // Datum skartace se přepočítá: den a měsíc odeslání v novém roce.
        if (c.Handover is { } ho) c.ShredDate = Infrastructure.AppTime.ShredDate(ho.SubmittedAt, year);
        info.UpdatedAt = now;
        info.UpdatedById = uid;
        db.ShredYearChanges.Add(new ShredYearChange { CaseId = c.Id, OldYear = old, NewYear = year, Reason = reason, ChangedAt = now, ChangedById = uid });
        // cases.updated_at se záměrně nemění – PČR změnu nevidí ani nepřímo (řazení svých případů).
        audit.Add(AuditService.Actions.ShredYearChanged, caseId: c.Id, target: c.Handover?.Number,
            detail: $"rok skartace {old} → {year}; důvod: {reason}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (MmchResult.Ok, null);
    }

    /// <summary>
    /// Zařazení („Neurčeno“ → druh) nebo oprava druhu přestupku (dopravní ↔ obecný). Údaj PČR v případu i snímku zůstává,
    /// platný druh je v mmch_case_info, historie v offense_kind_changes (aplikace smí jen přidávat), audit.
    /// Zařadit „Neurčeno“ smí kdokoli z MMCH, kdo případ vidí (má skupinu); opravit jen člen skupiny, kam případ právě
    /// patří – a to s povinným důvodem. Případ tím přejde do druhé skupiny (uživatel bez ní ho přestane vidět).
    /// </summary>
    public async Task<(MmchResult Result, string? Error)> ChangeOffenseKindAsync(ClaimsPrincipal user, Guid caseId, OffenseKind? newKind,
        string? reason, long expectedVersion, CancellationToken ct = default)
    {
        reason = Normalize(reason);
        if (newKind is not (OffenseKind.Traffic or OffenseKind.General))
            return (MmchResult.Invalid, "Zvolte druh přestupku (dopravní / obecný).");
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
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (MmchResult.Ok, null);
    }

    private async Task<MmchResult> DeniedAsync(Guid caseId, string target, CancellationToken ct)
    {
        await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: caseId, target: target, success: false, ct: ct);
        return MmchResult.NotFound;
    }

    private static string? Normalize(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Replace("\r\n", "\n");
}
