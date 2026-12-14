using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Infrastructure;

public static class AppClaims
{
    public const string FullName = "pcrmmch:full_name";
    /// <summary>Přítomen, dokud si uživatel nezmění dočasné heslo.</summary>
    public const string MustChangePassword = "pcrmmch:must_change_password";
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
        [ChangePasswordPath, "/Account/Logout", "/Account/AccessDenied", "/health", "/css", "/img", "/branding", "/favicon.ico", "/Error"];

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
    IUserConfirmation<AppUser> confirmation)
    : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(AppUser user) =>
        user.IsActive && await base.CanSignInAsync(user);
}
