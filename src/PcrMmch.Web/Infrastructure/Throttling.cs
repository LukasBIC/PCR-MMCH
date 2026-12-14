using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Infrastructure;

public enum ThrottleDecision { Allowed, FirstSuppressed, Suppressed }

/// <summary>
/// Jednoduché počítadlo v pevných oknech (v paměti procesu). Slouží k omezení zápisů do neměnného auditu,
/// aby ho nešlo zahltit smyčkou požadavků (např. odepřené přístupy). Po restartu se počítá znovu.
/// </summary>
public class AuditThrottle(TimeProvider time)
{
    private sealed class Window { public long Start; public int Count; }
    private readonly ConcurrentDictionary<string, Window> _windows = new();

    public ThrottleDecision Check(string key, int limit, TimeSpan window)
    {
        if (limit <= 0) return ThrottleDecision.Allowed;
        var now = time.GetUtcNow().UtcTicks;
        if (_windows.Count > 10_000) Prune(now, window);
        var w = _windows.GetOrAdd(key, _ => new Window { Start = now });
        lock (w)
        {
            if (now - w.Start >= window.Ticks) { w.Start = now; w.Count = 0; }
            w.Count++;
            return w.Count <= limit ? ThrottleDecision.Allowed
                : w.Count == limit + 1 ? ThrottleDecision.FirstSuppressed
                : ThrottleDecision.Suppressed;
        }
    }

    private void Prune(long now, TimeSpan window)
    {
        foreach (var (k, w) in _windows)
            if (now - w.Start >= window.Ticks) _windows.TryRemove(k, out _);
    }
}

/// <summary>
/// Omezení pokusů o přihlášení podle IP adresy klienta (za proxy jde o adresu z X-Forwarded-For od důvěryhodné
/// proxy). Doplňuje zámek účtu: brání zkoušení jednoho hesla na mnoho účtů a hromadnému zamykání účtů.
/// GET přihlašovací stránky se neomezuje.
/// </summary>
public static class LoginRateLimiting
{
    public const string Policy = "login";

    public static IServiceCollection AddLoginRateLimiting(this IServiceCollection services, SecurityOptions o) =>
        services.AddRateLimiter(r =>
        {
            r.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            r.AddPolicy(Policy, ctx =>
                HttpMethods.IsPost(ctx.Request.Method) && o.LoginAttemptsPerWindow > 0
                    ? RateLimitPartition.GetFixedWindowLimiter(ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = o.LoginAttemptsPerWindow,
                        Window = TimeSpan.FromSeconds(Math.Max(1, o.LoginWindowSeconds)),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    })
                    : RateLimitPartition.GetNoLimiter("-"));
            r.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                http.Response.Headers.RetryAfter = Math.Max(1, o.LoginWindowSeconds).ToString();
                var sp = http.RequestServices;
                // Do auditu jen první odmítnutí v okně za danou adresu (bez zadaného jména).
                if (sp.GetRequiredService<AuditThrottle>().Check("login-limit:" + ClientKey(http), 1,
                        TimeSpan.FromSeconds(Math.Max(1, o.LoginWindowSeconds))) == ThrottleDecision.Allowed)
                {
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger("LoginRateLimit")
                        .LogWarning("Překročen limit pokusů o přihlášení z jedné adresy ({Limit} za {Seconds} s)", o.LoginAttemptsPerWindow, o.LoginWindowSeconds);
                    await sp.GetRequiredService<AuditService>().WriteAsync(AuditService.Actions.LoginRateLimited,
                        detail: $"limit={o.LoginAttemptsPerWindow}/{o.LoginWindowSeconds}s", success: false, userName: "anonymous", ct: ct);
                }
            };
        });

    private static string ClientKey(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
