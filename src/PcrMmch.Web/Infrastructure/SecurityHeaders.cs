namespace PcrMmch.Web.Infrastructure;

/// <summary>Bezpečnostní hlavičky pro všechny odpovědi. CSP nepovoluje inline skripty ani inline styly.</summary>
public static class SecurityHeaders
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; media-src 'self'; " +
        "font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                h.ContentSecurityPolicy = ContentSecurityPolicy;
                h.XFrameOptions = "DENY";
                h.XContentTypeOptions = "nosniff";
                h["Referrer-Policy"] = "no-referrer";
                h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
                h["Cross-Origin-Opener-Policy"] = "same-origin";
                // Stránky s osobními údaji necacheovat; statické soubory si cache řídí samy.
                if (!h.ContainsKey("Cache-Control"))
                    h.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            await next();
        });
}
