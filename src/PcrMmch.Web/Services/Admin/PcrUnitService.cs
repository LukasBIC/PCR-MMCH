using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services.Admin;

public record PcrUnitRow(Guid Id, string Name, bool IsActive, int Users, int Cases);

/// <summary>
/// Číselník útvarů PČR (0.12.1). Útvar určuje, které případy uživatelé PČR vidí v režimu Access:PcrVisibility=Unit.
/// Útvar se nemaže (případy na něj odkazují) – jen deaktivuje. Přejmenování přepíše i název útvaru v profilu
/// uživatelů (do nových protokolů); odeslané protokoly a snímky se nemění.
/// </summary>
public partial class PcrUnitService(AppDbContext db, AuditService audit, TimeProvider time)
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string Normalize(string? name) => Spaces().Replace(name ?? "", " ").Trim();

    public Task<List<PcrUnitRow>> ListAsync(CancellationToken ct = default) =>
        db.PcrUnits.AsNoTracking().OrderByDescending(u => u.IsActive).ThenBy(u => u.Name)
            .Select(u => new PcrUnitRow(u.Id, u.Name, u.IsActive,
                db.Users.Count(x => x.UnitId == u.Id && x.DeletedAt == null),
                db.Cases.Count(c => c.PcrUnitId == u.Id)))
            .ToListAsync(ct);

    public Task<List<PcrUnit>> ActiveAsync(CancellationToken ct = default) =>
        db.PcrUnits.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.Name).ToListAsync(ct);

    private async Task<string?> ValidateAsync(string name, Guid? exceptId, CancellationToken ct)
    {
        if (name.Length == 0) return "Vyplňte název útvaru.";
        if (name.Length > UserAdminService.UnitMax) return $"Název útvaru může mít nejvýše {UserAdminService.UnitMax} znaků.";
        var lower = name.ToLowerInvariant();
        if (await db.PcrUnits.AnyAsync(u => u.Id != exceptId && u.Name.ToLower() == lower, ct))
            return "Útvar s tímto názvem už existuje.";
        return null;
    }

    public async Task<UserAdminResult> CreateAsync(string? name, CancellationToken ct = default)
    {
        name = Normalize(name);
        if (await ValidateAsync(name, null, ct) is { } error) return UserAdminResult.Fail(error);
        var unit = new PcrUnit { Id = Guid.NewGuid(), Name = name, IsActive = true, CreatedAt = time.GetUtcNow() };
        db.PcrUnits.Add(unit);
        audit.Add(AuditService.Actions.UnitCreated, target: name);
        await db.SaveChangesAsync(ct);
        return new(true, UserId: unit.Id);
    }

    public async Task<UserAdminResult> RenameAsync(Guid id, string? name, CancellationToken ct = default)
    {
        var unit = await db.PcrUnits.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (unit is null) return UserAdminResult.Fail("Útvar neexistuje.");
        name = Normalize(name);
        if (unit.Name == name) return new(true);
        if (await ValidateAsync(name, id, ct) is { } error) return UserAdminResult.Fail(error);
        var old = unit.Name;
        unit.Name = name;
        audit.Add(AuditService.Actions.UnitRenamed, target: name, detail: $"{old} → {name}");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await db.Users.Where(u => u.UnitId == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Unit, name), ct);
        await tx.CommitAsync(ct);
        return new(true);
    }

    public async Task<UserAdminResult> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var unit = await db.PcrUnits.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (unit is null) return UserAdminResult.Fail("Útvar neexistuje.");
        if (unit.IsActive == active) return new(true);
        unit.IsActive = active;
        audit.Add(active ? AuditService.Actions.UnitActivated : AuditService.Actions.UnitDeactivated, target: unit.Name);
        await db.SaveChangesAsync(ct);
        return new(true);
    }
}
