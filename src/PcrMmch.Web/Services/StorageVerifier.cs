using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

public record StorageProblem(string Kind, string Item, string Detail);

public record StorageReport(int AttachmentsChecked, int ProtocolsChecked, long BytesHashed, IReadOnlyList<StorageProblem> Problems)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// Kontrola úložiště proti databázi: existence a velikost souborů, SHA-256 videí i protokolů,
/// osiřelé soubory bez záznamu. Používá se po obnově ze zálohy a jako pravidelná provozní kontrola
/// (CLI: verify-storage). Nic nemění. Hlášení neobsahuje původní názvy souborů ani údaje o případu.
/// </summary>
public class StorageVerifier(AppDbContext db, IOptions<StorageOptions> storage)
{
    public async Task<StorageReport> VerifyAsync(bool hash = true, CancellationToken ct = default)
    {
        var root = storage.Value.Root;
        var problems = new List<StorageProblem>();
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        long hashed = 0;

        var attachments = await db.Attachments.AsNoTracking()
            .Where(a => a.Status == AttachmentStatus.Complete)
            .Select(a => new { a.Id, a.StorageKey, a.SizeBytes, a.Sha256, Purged = a.Case!.PurgedAt != null })
            .ToListAsync(ct);
        var checkedAtt = 0;
        foreach (var a in attachments)
        {
            var path = Path.GetFullPath(Path.Combine(root, a.StorageKey));
            referenced.Add(path);
            if (a.Purged)
            {
                if (File.Exists(path)) problems.Add(new("purged-file-present", $"attachment:{a.Id}", "soubor skartovaného případu stále existuje"));
                continue;
            }
            checkedAtt++;
            var fi = new FileInfo(path);
            if (!fi.Exists) { problems.Add(new("missing", $"attachment:{a.Id}", a.StorageKey)); continue; }
            if (fi.Length != a.SizeBytes) { problems.Add(new("size", $"attachment:{a.Id}", $"{fi.Length} B, očekáváno {a.SizeBytes} B")); continue; }
            if (hash)
            {
                var sha = await HashAsync(path, ct);
                hashed += fi.Length;
                if (!string.Equals(sha, a.Sha256, StringComparison.OrdinalIgnoreCase))
                    problems.Add(new("sha256", $"attachment:{a.Id}", "kontrolní součet nesouhlasí"));
            }
        }

        var handovers = await db.Handovers.AsNoTracking()
            .Select(h => new { h.Number, h.ProtocolStorageKey, h.ProtocolSha256, h.ReceiptStorageKey, h.ReceiptSha256, Purged = db.Cases.Any(c => c.Id == h.CaseId && c.PurgedAt != null) })
            .ToListAsync(ct);
        var checkedProt = 0;
        foreach (var h in handovers.Where(h => h.ProtocolStorageKey.Length > 0))
        {
            var path = Path.GetFullPath(Path.Combine(root, h.ProtocolStorageKey));
            referenced.Add(path);
            checkedProt++;
            if (!File.Exists(path)) { problems.Add(new("missing", $"protocol:{h.Number}", h.ProtocolStorageKey)); continue; }
            var sha = await HashAsync(path, ct);
            if (!string.Equals(sha, h.ProtocolSha256, StringComparison.OrdinalIgnoreCase))
                problems.Add(new("sha256", $"protocol:{h.Number}", "kontrolní součet protokolu nesouhlasí"));
        }

        foreach (var h in handovers.Where(h => !string.IsNullOrEmpty(h.ReceiptStorageKey)))
        {
            var path = Path.GetFullPath(Path.Combine(root, h.ReceiptStorageKey!));
            referenced.Add(path);
            checkedProt++;
            if (!File.Exists(path)) { problems.Add(new("missing", $"receipt:{h.Number}", h.ReceiptStorageKey!)); continue; }
            var sha = await HashAsync(path, ct);
            if (!string.Equals(sha, h.ReceiptSha256, StringComparison.OrdinalIgnoreCase))
                problems.Add(new("sha256", $"receipt:{h.Number}", "kontrolní součet potvrzení o převzetí nesouhlasí"));
        }

        foreach (var dir in new[] { storage.Value.FilesDir, storage.Value.ProtocolsDir, storage.Value.ReceiptsDir })
        {
            if (!Directory.Exists(dir)) { problems.Add(new("missing-dir", Path.GetFileName(dir), dir)); continue; }
            foreach (var f in Directory.EnumerateFiles(dir))
                if (!referenced.Contains(Path.GetFullPath(f)))
                    problems.Add(new("orphan", Path.GetRelativePath(root, f), "soubor bez záznamu v databázi"));
        }
        return new(checkedAtt, checkedProt, hashed, problems);
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));
    }
}
