using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class LoginModel(SignInManager<AppUser> signIn, UserManager<AppUser> users, AuditService audit, TimeProvider time) : PageModel
{
    /// <summary>Jedna hláška pro všechny neúspěchy – neprozrazuje, zda účet existuje, je zablokovaný nebo neaktivní.</summary>
    public const string FailedMessage = "Přihlášení se nezdařilo. Zkontrolujte jméno a heslo; po opakovaných neúspěšných pokusech je účet dočasně zablokován.";

    [BindProperty] public InputModel Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public string? Error { get; private set; }

    public class InputModel
    {
        [Required(ErrorMessage = "Zadejte uživatelské jméno.")]
        [StringLength(256)]
        [Display(Name = "Uživatelské jméno")]
        public string UserName { get; set; } = "";

        [Required(ErrorMessage = "Zadejte heslo.")]
        [StringLength(256)]
        [DataType(DataType.Password)]
        [Display(Name = "Heslo")]
        public string Password { get; set; } = "";
    }

    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? LocalRedirect("/") : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var userName = Input.UserName.Trim();
        var result = await signIn.PasswordSignInAsync(userName, Input.Password, isPersistent: false, lockoutOnFailure: true);
        var user = await users.FindByNameAsync(userName);
        var target = userName.Length > 100 ? userName[..100] : userName;

        if (result.Succeeded && user is not null)
        {
            user.LastLoginAt = time.GetUtcNow();
            await users.UpdateAsync(user);
            await audit.WriteAsync(AuditService.Actions.LoginSuccess, target: target, userId: user.Id, userName: user.UserName);
            if (user.MustChangePassword)
                return LocalRedirect("/Account/ChangePassword");
            return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/");
        }

        var reason = result.IsLockedOut ? "locked_out" : result.IsNotAllowed ? "not_allowed" : "invalid_credentials";
        await audit.WriteAsync(AuditService.Actions.LoginFailed, target: target, detail: reason, success: false,
            userId: user?.Id, userName: user?.UserName ?? "anonymous");
        Error = FailedMessage;
        return Page();
    }
}
