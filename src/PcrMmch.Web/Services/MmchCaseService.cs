using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

public enum MmchResult { Ok, AlreadyDone, NotFound, Conflict, Invalid }

/// <summary>
/// Úkony MMCH nad přijatým případem: potvrzení převzetí a interní evidence (eSPIS, poznámka).
/// Interní evidence je v samostatné tabulce mmch_case_info, údaje PČR se nikdy nemění.
/// </summary>
public class MmchCaseService(AppDbContext db, CaseAccessService access, AuditService audit, TimeProvider time)
{
    public const int EspisMaxLength = 100;
    public const int NoteMaxLength = 4000;

    public async Task<MmchResult> ReceiveAsync(ClaimsPrincipal user, Guid caseId, CancellationToken ct = default)
    {
        if (await access.FindForMmchAsync(user, caseId, ct: ct) is null)
            return await DeniedAsync(caseId, "receive", ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
        db.ChangeTracker.Clear();
        var c = await db.Cases.Include(x => x.Handover).FirstAsync(x => x.Id == caseId, ct);
        if (c.Status != CaseStatus.Submitted)
            return MmchResult.AlreadyDone;

        var now = time.GetUtcNow();
        c.Status = CaseStatus.Received;
        c.ReceivedAt = now;
        c.ReceivedById = CaseAccessService.UserId(user);
        c.UpdatedAt = now;
        audit.Add(AuditService.Actions.CaseReceived, caseId: c.Id, target: c.Handover?.Number);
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

    private async Task<MmchResult> DeniedAsync(Guid caseId, string target, CancellationToken ct)
    {
        await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: caseId, target: target, success: false, ct: ct);
        return MmchResult.NotFound;
    }

    private static string? Normalize(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Replace("\r\n", "\n");
}
