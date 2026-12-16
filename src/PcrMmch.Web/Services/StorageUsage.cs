using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

/// <summary>
/// Obsazení úložiště pro levý panel (od 0.9.3): dokončená videa aplikace vůči místu, které je jim k dispozici
/// (obsazeno + volné na oddílu úložiště). Sdílený prostředek – nezávisí na skupinách uživatele.
/// </summary>
public class StorageUsageService(AppDbContext db, IFreeSpaceProbe freeSpace, IOptions<StorageOptions> storage)
{
    public async Task<StorageLine> GetAsync(CancellationToken ct = default)
    {
        var used = await db.Attachments.Where(a => a.Status == AttachmentStatus.Complete).SumAsync(a => (long?)a.SizeBytes, ct) ?? 0;
        return new StorageLine(used, freeSpace.AvailableBytes(storage.Value.Root));
    }
}

/// <summary>„Úložiště 96,5 MB / 84,9 GB (0,1 %)“ – obsazeno / k dispozici celkem (obsazeno + volné).</summary>
public record StorageLine(long UsedBytes, long FreeBytes)
{
    public const double WarnPercent = 80;
    public long TotalBytes => UsedBytes + FreeBytes;
    public double Percent => TotalBytes <= 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
    public bool Warning => Percent > WarnPercent;
    public string PercentText => Percent.ToString(Percent < 10 ? "0.0" : "0", AppTime.Culture) + " %";
    public string Text => $"{Size(UsedBytes)} / {Size(TotalBytes)} ({PercentText})";

    /// <summary>Velikost s jedním desetinným místem (MB, GB, TB).</summary>
    public static string Size(long bytes)
    {
        const double mb = 1L << 20, gb = 1L << 30, tb = 1L << 40;
        return bytes >= tb ? (bytes / tb).ToString("0.0", AppTime.Culture) + " TB"
            : bytes >= gb ? (bytes / gb).ToString("0.0", AppTime.Culture) + " GB"
            : (bytes / mb).ToString("0.0", AppTime.Culture) + " MB";
    }
}
