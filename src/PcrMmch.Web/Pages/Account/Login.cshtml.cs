using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class LoginModel(SignInManager<AppUser> signIn, UserManager<AppUser> users, AuditService audit, TimeProvider time,
    IPasswordHasher<AppUser> hasher) : PageModel
{
    /// <summary>Cíl auditu u neexistujícího účtu: zadané jméno se neukládá (může jít o omylem vepsané heslo).</summary>
    public const string UnknownAccountTarget = "neznámý účet";

    private static string? _dummyHash;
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
        var user = await users.FindByNameAsync(userName);
        Microsoft.AspNetCore.Identity.SignInResult result;
        if (user is null)
        {
            // Stejně náročné ověření hesla jako u existujícího účtu – doba odpovědi neprozradí, zda účet existuje.
            _dummyHash ??= hasher.HashPassword(new AppUser(), Guid.NewGuid().ToString("N"));
            hasher.VerifyHashedPassword(new AppUser(), _dummyHash, Input.Password);
            result = Microsoft.AspNetCore.Identity.SignInResult.Failed;
        }
        else
        {
            result = await signIn.PasswordSignInAsync(user, Input.Password, isPersistent: false, lockoutOnFailure: true);
        }
        // Do auditu jen jméno existujícího účtu (z databáze), nikdy text zadaný do pole.
        var target = user?.UserName ?? UnknownAccountTarget;

        if (result.Succeeded && user is not null)
        {
            user.LastLoginAt = time.GetUtcNow();
            await users.UpdateAsync(user);
            await audit.WriteAsync(AuditService.Actions.LoginSuccess, target: target, userId: user.Id, userName: user.UserName);
            if (user.MustChangePassword)
                return LocalRedirect("/Account/ChangePassword");
            // Stránky účtu (např. stará adresa „Přístup odepřen“) se rozbalí na původní cíl, cizí adresy se zahodí.
            return LocalRedirect(ReturnUrls.Normalize(ReturnUrl, Url) ?? "/");
        }

        var reason = result.IsLockedOut ? "locked_out" : result.IsNotAllowed ? "not_allowed" : "invalid_credentials";
        await audit.WriteAsync(AuditService.Actions.LoginFailed, target: target, detail: reason, success: false,
            userId: user?.Id, userName: user?.UserName ?? "anonymous");
        Error = FailedMessage;
        return Page();
    }
}
