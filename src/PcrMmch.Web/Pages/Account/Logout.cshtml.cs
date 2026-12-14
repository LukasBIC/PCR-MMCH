using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class LogoutModel(SignInManager<AppUser> signIn, AuditService audit) : PageModel
{
    public IActionResult OnGet() => LocalRedirect("/");

    public async Task<IActionResult> OnPostAsync()
    {
        await audit.WriteAsync(AuditService.Actions.Logout);
        await signIn.SignOutAsync();
        return LocalRedirect("/Account/Login");
    }
}
