using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Admin;

/// <summary>
/// Jednorázové odstranění testovacích případů (příkaz <c>purge-test-cases</c>): výběr výhradně výčtem čísel předání,
/// výchozí dry-run, mazání stejnou cestou jako skartace (<see cref="ShredJob.PurgeTestCaseAsync"/>). Volitelně vrátí
/// číslování předání na začátek – jen když v databázi nezůstal žádný případ.
/// </summary>
public partial class TestCasePurge(AppDbContext db, ShredJob shred, IOptions<StorageOptions> storage, TimeProvider time)
{
    public const int MaxIds = 100;

    [GeneratedRegex(@"^PRE-\d{4}-\d{6}$")]
    public static partial Regex NumberPattern();

    public sealed record Item(Guid CaseId, string Number, string CaseNumber, CaseStatus Status, int Files, int MissingFiles, long Bytes);

    public sealed record Plan(IReadOnlyList<Item> Found, IReadOnlyList<string> NotFound, int CasesInDb)
    {
        public int CasesRemaining => CasesInDb - Found.Count;
    }

    /// <summary>Rozebere „PRE-…,PRE-…“; null = neplatný vstup (prázdný, neplatný tvar, příliš mnoho).</summary>
    public static (IReadOnlyList<string>? Numbers, string? Error) ParseIds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (null, "Chybí --ids (výčet čísel předání, např. PRE-2026-000001,PRE-2026-000002).");
        var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.ToUpperInvariant()).Distinct().ToList();
        var bad = parts.Where(p => !NumberPattern().IsMatch(p)).ToList();
        if (parts.Count == 0) return (null, "--ids neobsahuje žádné číslo předání.");
        if (bad.Count > 0) return (null, $"Neplatné číslo předání: {string.Join(", ", bad)} (očekává se PRE-rrrr-nnnnnn; zástupné znaky ani „vše“ nejsou povolené).");
        if (parts.Count > MaxIds) return (null, $"Najednou lze odstranit nejvýše {MaxIds} případů.");
        return (parts, null);
    }

    public async Task<Plan> PlanAsync(IReadOnlyList<string> numbers, CancellationToken ct = default)
    {
        var rows = await db.Handovers.AsNoTracking().Where(h => numbers.Contains(h.Number))
            .Select(h => new
            {
                h.CaseId, h.Number, h.Case!.CaseNumber, h.Case.Status, h.ProtocolStorageKey, h.ReceiptStorageKey,
                Attachments = h.Case.Attachments.Select(a => a.StorageKey).ToList(),
            })
            .ToListAsync(ct);
        var root = Path.GetFullPath(storage.Value.Root);
        var found = rows.OrderBy(r => r.Number, StringComparer.Ordinal).Select(r =>
        {
            var keys = r.Attachments.Append(r.ProtocolStorageKey).Append(r.ReceiptStorageKey).Where(k => !string.IsNullOrEmpty(k)).ToList();
            long bytes = 0;
            var missing = 0;
            foreach (var k in keys)
            {
                var fi = new FileInfo(Path.GetFullPath(Path.Combine(root, k!)));
                if (fi.FullName.StartsWith(root, StringComparison.Ordinal) && fi.Exists) bytes += fi.Length;
                else missing++;
            }
            return new Item(r.CaseId, r.Number, r.CaseNumber, r.Status, keys.Count, missing, bytes);
        }).ToList();
        var notFound = numbers.Where(n => found.All(f => f.Number != n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        return new Plan(found, notFound, await db.Cases.CountAsync(ct));
    }

    public bool HasShredRole => shred.ShredConnectionString() is not null;

    public Task<ShredJob.PurgedCase?> DeleteAsync(Item item, CancellationToken ct = default) => shred.PurgeTestCaseAsync(item.CaseId, ct);

    /// <summary>
    /// Pod skartační rolí v jedné transakci: zamkne případy a předání (souběžné odeslání počká), ověří, že žádný případ
    /// nezůstal, a nastaví sekvenci tak, aby další předání dostalo pořadové číslo 1. Vrací chybu, nebo null = hotovo.
    /// </summary>
    public async Task<string?> ResetNumberingAsync(CancellationToken ct = default)
    {
        var cs = shred.ShredConnectionString();
        if (cs is null) return "Chybí skartační DB role (SHRED_DB_PASSWORD).";
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        async Task<object?> Scalar(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            return await cmd.ExecuteScalarAsync(ct);
        }
        await Scalar("LOCK TABLE cases, handovers IN EXCLUSIVE MODE");
        var remaining = (long)(await Scalar("SELECT count(*) FROM cases"))!;
        if (remaining > 0)
            return $"Číslování nevráceno: v databázi zůstává {remaining} případů (včetně rozpracovaných).";
        long last;
        bool called;
        await using (var cmd = new NpgsqlCommand("SELECT last_value, is_called FROM handover_number_seq", conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            (last, called) = (r.GetInt64(0), r.GetBoolean(1));
        }
        await Scalar("SELECT setval('handover_number_seq', 1, false)");
        var next = $"PRE-{AppTime.ToLocal(time.GetUtcNow()).Year}-000001";
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO audit_events (at, user_id, user_name, action, case_id, target, detail, ip_address, success)
            VALUES (@at, NULL, @user, @action, NULL, 'handover_number_seq', @detail, NULL, TRUE)
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("at", time.GetUtcNow());
            cmd.Parameters.AddWithValue("user", ShredJob.TestPurgeUser);
            cmd.Parameters.AddWithValue("action", AuditService.Actions.NumberingReset);
            cmd.Parameters.AddWithValue("detail", called
                ? $"Číslování předání vráceno na začátek; dosud poslední pořadové číslo {last}; další předání {next}"
                : $"Číslování předání vráceno na začátek (dosud nepoužito); další předání {next}");
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return null;
    }
}
