using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

/// <summary>Při startu založí podadresáře úložiště a ověří, že je zapisovatelné.</summary>
public static class StorageInitializer
{
    private const UnixFileMode Mode0750 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                          | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
    private const UnixFileMode Mode0700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// Podadresáře 0750, klíče Data Protection 0700. U existujících podadresářů se práva zúží;
    /// kořen (připojený zvenku) se nemění – jeho práva nastavuje správce hostitele.
    /// </summary>
    public static void EnsureDirectories(StorageOptions o)
    {
        Directory.CreateDirectory(o.Root);
        foreach (var dir in new[] { o.FilesDir, o.ProtocolsDir, o.ReceiptsDir, o.TempDir, o.MailDropDir, o.QuarantineDir })
            Ensure(dir, Mode0750);
        Ensure(o.KeysDir, Mode0700);
    }

    private static void Ensure(string dir, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(dir);
            return;
        }
        var info = Directory.CreateDirectory(dir, mode);
        if (info.UnixFileMode != mode)
        {
            try { File.SetUnixFileMode(dir, mode); }
            catch (UnauthorizedAccessException) { /* cizí vlastník – ponecháme, healthcheck ověří zápis */ }
        }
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

public class StorageHealthCheck(IOptions<StorageOptions> options, IFreeSpaceProbe freeSpace) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var o = options.Value;
        if (!StorageInitializer.IsWritable(o))
            return Task.FromResult(HealthCheckResult.Unhealthy("Úložiště není zapisovatelné."));

        var free = freeSpace.AvailableBytes(o.Root) / 1024 / 1024;
        return Task.FromResult(free < o.MinFreeSpaceMb
            ? HealthCheckResult.Degraded($"Málo volného místa: {free} MB.")
            : HealthCheckResult.Healthy());
    }
}
