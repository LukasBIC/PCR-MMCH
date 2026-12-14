using System.Text;
using Microsoft.Extensions.Options;

namespace PcrMmch.Web.Infrastructure;

/// <summary>
/// Barvy a logo z konfigurace. Barvy se servírují jako samostatný CSS soubor (/branding.css),
/// protože CSP nepovoluje inline styly. Logo se čte z <see cref="BrandingOptions.LogoPath"/>, jinak neutrální piktogram.
/// </summary>
public static class Branding
{
    public static IEndpointRouteBuilder MapBranding(this IEndpointRouteBuilder app)
    {
        app.MapGet("/branding.css", (IOptions<BrandingOptions> o) =>
        {
            var c = o.Value.Colors;
            var sb = new StringBuilder(":root{");
            void Var(string name, string value, string fallback) =>
                sb.Append("--brand-").Append(name).Append(':').Append(BrandColors.IsValid(value) ? value : fallback).Append(';');
            var d = new BrandColors();
            Var("primary", c.Primary, d.Primary);
            Var("primary-strong", c.PrimaryStrong, d.PrimaryStrong);
            Var("dark", c.Dark, d.Dark);
            Var("light", c.Light, d.Light);
            Var("lime", c.Lime, d.Lime);
            Var("orange", c.Orange, d.Orange);
            sb.Append('}');
            return Results.Text(sb.ToString(), "text/css; charset=utf-8");
        }).AllowAnonymous().CacheOutputHeaders(TimeSpan.FromHours(1));

        app.MapGet("/branding/logo", (IOptions<BrandingOptions> o, IWebHostEnvironment env) =>
        {
            var path = o.Value.LogoPath;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var type = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".svg" => "image/svg+xml",
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    _ => null,
                };
                if (type is not null)
                    return Results.File(path, type);
            }
            return Results.File(env.WebRootFileProvider.GetFileInfo("img/logo-neutral.svg").CreateReadStream(), "image/svg+xml");
        }).AllowAnonymous().CacheOutputHeaders(TimeSpan.FromHours(1));

        return app;
    }

    private static RouteHandlerBuilder CacheOutputHeaders(this RouteHandlerBuilder b, TimeSpan maxAge) =>
        b.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = $"public, max-age={(int)maxAge.TotalSeconds}";
            return await next(ctx);
        });
}
