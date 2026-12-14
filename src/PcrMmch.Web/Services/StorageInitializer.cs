using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

/// <summary>Při startu založí podadresáře úložiště a ověří, že je zapisovatelné.</summary>
public static class StorageInitializer
{
    public static void EnsureDirectories(StorageOptions o)
    {
        foreach (var dir in new[] { o.Root, o.FilesDir, o.ProtocolsDir, o.TempDir, o.KeysDir, o.MailDropDir })
            Directory.CreateDirectory(dir);
    }

    public static bool IsWritable(StorageOptions o)
    {
        try
        {
            var probe = Path.Combine(o.TempDir, $".probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public class StorageHealthCheck(IOptions<StorageOptions> options) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    public Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var o = options.Value;
        if (!StorageInitializer.IsWritable(o))
            return Task.FromResult(Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("Úložiště není zapisovatelné."));

        var free = new DriveInfo(Path.GetFullPath(o.Root)).AvailableFreeSpace / 1024 / 1024;
        return Task.FromResult(free < o.MinFreeSpaceMb
            ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Degraded($"Málo volného místa: {free} MB.")
            : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());
    }
}
