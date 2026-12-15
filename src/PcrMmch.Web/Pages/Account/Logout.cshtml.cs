using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class LogoutModel(SignInManager<AppUser> signIn, AuditService audit) : PageModel
{
    public IActionResult OnGet() => LocalRedirect("/");

    /// <param name="returnUrl">Kam se vrátit po přihlášení (jen lokální adresa) – „Přihlásit se jako jiný uživatel“.</param>
    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        await audit.WriteAsync(AuditService.Actions.Logout);
        await signIn.SignOutAsync();
        var target = PcrMmch.Web.Infrastructure.ReturnUrls.Normalize(returnUrl, Url);
        return LocalRedirect(target is null ? "/Account/Login" : "/Account/Login?ReturnUrl=" + Uri.EscapeDataString(target));
    }
}
