using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Antivirus;

/// <summary>Stav clamd pro přehled správce: dostupnost, verze a stáří virové databáze.</summary>
public sealed record AntivirusStatus(bool Enabled, bool Reachable, ClamdVersion? Version, string? Error, DateTimeOffset CheckedAt,
    TimeSpan? DatabaseAge, bool DatabaseOutdated);

/// <summary>
/// Dotaz na clamd (VERSION) při každém zobrazení přehledu správce – vždy aktuální stav. Souběžné dotazy se řadí za sebe;
/// čekání omezuje časový limit spojení (Antivirus:ConnectTimeoutSeconds).
/// </summary>
public class AntivirusStatusService(ClamdClient clamd, IOptions<AntivirusOptions> options, TimeProvider time)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<AntivirusStatus> GetAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        var now = time.GetUtcNow();
        if (!o.Enabled) return new(false, false, null, null, now, null, false);
        await gate.WaitAsync(ct);
        try
        {
            var v = await clamd.VersionAsync(ct);
            TimeSpan? age = v.DatabaseDate is { } d ? now - d : null;
            return new(true, true, v, null, now, age, age is null || age > TimeSpan.FromHours(o.DatabaseMaxAgeHours));
        }
        catch (ClamdUnavailableException ex)
        {
            return new(true, false, null, ex.Message, now, null, false);
        }
        finally { gate.Release(); }
    }
}
