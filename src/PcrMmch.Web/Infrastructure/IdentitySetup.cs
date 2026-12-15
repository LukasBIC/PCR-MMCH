using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Infrastructure;

public static class AppClaims
{
    public const string FullName = "pcrmmch:full_name";
    /// <summary>Přítomen, dokud si uživatel nezmění dočasné heslo.</summary>
    public const string MustChangePassword = "pcrmmch:must_change_password";
    /// <summary>Čas přihlášení heslem (Unix sekundy) – základ absolutního limitu relace.</summary>
    public const string AuthTime = "pcrmmch:auth_time";
}

/// <summary>
/// Absolutní limit relace (Security:SessionAbsoluteHours). Čas přihlášení nese claim <see cref="AppClaims.AuthTime"/>;
/// při obnově principalu (security stamp) se přenáší, při změně hesla se zachová.
/// </summary>
public static class SessionLifetime
{
    public static long? AuthTime(ClaimsPrincipal? p) =>
        long.TryParse(p?.FindFirstValue(AppClaims.AuthTime), out var t) ? t : null;

    /// <summary>Vyprší relace? Chybějící čas přihlášení (starší cookie) se bere jako vypršelá.</summary>
    public static bool IsExpired(ClaimsPrincipal p, DateTimeOffset now, int absoluteHours) =>
        absoluteHours > 0 && (AuthTime(p) is not { } t || now.ToUnixTimeSeconds() - t >= absoluteHours * 3600L);

    public static async Task ValidateAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieValidatePrincipalContext ctx)
    {
        var sp = ctx.HttpContext.RequestServices;
        var hours = sp.GetRequiredService<IOptions<SecurityOptions>>().Value.SessionAbsoluteHours;
        if (ctx.Principal is { } p && IsExpired(p, sp.GetRequiredService<TimeProvider>().GetUtcNow(), hours))
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            await sp.GetRequiredService<PcrMmch.Web.Services.AuditService>().WriteAsync(PcrMmch.Web.Services.AuditService.Actions.SessionExpired,
                target: p.Identity?.Name, detail: $"absolutní limit {hours} h",
                userId: Guid.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null, userName: p.Identity?.Name);
            return;
        }
        await SecurityStampValidator.ValidatePrincipalAsync(ctx);
    }
}

/// <summary>Doplní do přihlašovací cookie celé jméno a příznak povinné změny hesla.</summary>
public class AppClaimsPrincipalFactory(UserManager<AppUser> users, RoleManager<AppRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, AppRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var id = await base.GenerateClaimsAsync(user);
        id.AddClaim(new Claim(AppClaims.FullName, user.FullName));
        if (user.MustChangePassword)
            id.AddClaim(new Claim(AppClaims.MustChangePassword, "1"));
        return id;
    }
}

public static class ForcePasswordChange
{
    public const string ChangePasswordPath = "/Account/ChangePassword";

    private static readonly string[] AllowedPrefixes =
        [ChangePasswordPath, "/Account/Logout", "/Account/AccessDenied", "/health", "/css", "/img", "/branding", "/favicon.ico", "/Error", "/Napoveda"];

    /// <summary>Uživatel s dočasným heslem se dostane jen na změnu hesla a odhlášení.</summary>
    public static IApplicationBuilder UseForcePasswordChange(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            if (ctx.User.Identity?.IsAuthenticated == true
                && ctx.User.HasClaim(AppClaims.MustChangePassword, "1")
                && !AllowedPrefixes.Any(p => ctx.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
            {
                ctx.Response.Redirect(ChangePasswordPath);
                return;
            }
            await next();
        });
}

/// <summary>Odmítne přihlášení deaktivovaného účtu (výsledek NotAllowed). Platné cookie zneplatní změna security stampu při deaktivaci.</summary>
public class ActiveUserSignInManager(
    UserManager<AppUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<AppUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<AppUser>> logger,
    Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider schemes,
    IUserConfirmation<AppUser> confirmation,
    TimeProvider time)
    : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(AppUser user) =>
        user.IsActive && await base.CanSignInAsync(user);

    /// <summary>
    /// Doplní čas přihlášení. Při obnovení přihlášení téhož uživatele (změna hesla – RefreshSignInAsync) se původní
    /// čas zachová, aby šlo absolutní limit prodloužit jen novým přihlášením heslem.
    /// </summary>
    public override Task SignInWithClaimsAsync(AppUser user, Microsoft.AspNetCore.Authentication.AuthenticationProperties? authenticationProperties,
        IEnumerable<Claim> additionalClaims)
    {
        var current = Context.User;
        var sameUser = current?.FindFirstValue(ClaimTypes.NameIdentifier) == user.Id.ToString();
        var authTime = sameUser && SessionLifetime.AuthTime(current) is { } t ? t : time.GetUtcNow().ToUnixTimeSeconds();
        return base.SignInWithClaimsAsync(user, authenticationProperties,
            additionalClaims.Where(c => c.Type != AppClaims.AuthTime).Append(new Claim(AppClaims.AuthTime, authTime.ToString())));
    }
}
