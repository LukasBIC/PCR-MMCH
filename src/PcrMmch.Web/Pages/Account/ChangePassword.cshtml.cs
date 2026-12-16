using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class ChangePasswordModel(UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditService audit,
    Services.Mail.OutboxService outbox, Services.Mail.OutboxSignal signal) : PageModel
{
    /// <summary>Části loginu a jména, které heslo nesmí obsahovat – pro ukazatel splnění v prohlížeči (kontroluje i server).</summary>
    public string ForbiddenParts { get; private set; } = "";
    [BindProperty] public InputModel Input { get; set; } = new();
    public bool MustChange { get; private set; }
    public bool Changed { get; private set; }

    public class InputModel
    {
        [Required(ErrorMessage = "Zadejte současné heslo.")]
        [DataType(DataType.Password)]
        [Display(Name = "Současné (dočasné) heslo")]
        public string CurrentPassword { get; set; } = "";

        [Required(ErrorMessage = "Zadejte nové heslo.")]
        [StringLength(Services.Security.PasswordPolicy.MaxLength, ErrorMessage = "Nové heslo může mít nejvýše 256 znaků.")]
        [DataType(DataType.Password)]
        [Display(Name = "Nové heslo")]
        public string NewPassword { get; set; } = "";

        [Required(ErrorMessage = "Zopakujte nové heslo.")]
        [Compare(nameof(NewPassword), ErrorMessage = "Hesla se neshodují.")]
        [DataType(DataType.Password)]
        [Display(Name = "Nové heslo znovu")]
        public string ConfirmPassword { get; set; } = "";
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        MustChange = user.MustChangePassword;
        Fill(user);
        return Page();
    }

    private void Fill(AppUser user) =>
        ForbiddenParts = string.Join(" ", Services.Security.PasswordPolicy.ForbiddenParts(user.UserName, user.FullName));

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        MustChange = user.MustChangePassword;
        Fill(user);

        if (ModelState.IsValid && Input.NewPassword == Input.CurrentPassword)
            ModelState.AddModelError("Input.NewPassword", "Nové heslo se musí lišit od současného.");
        if (!ModelState.IsValid)
            return Page();

        var res = await users.ChangePasswordAsync(user, Input.CurrentPassword, Input.NewPassword);
        if (!res.Succeeded)
        {
            foreach (var e in res.Errors)
                ModelState.AddModelError(string.Empty, Translate(e));
            return Page();
        }

        // ChangePasswordAsync změnil security stamp → ostatní relace uživatele skončí do 1 minuty (SecurityStampValidator);
        // tato relace dostane nový stamp přes RefreshSignInAsync.
        user.MustChangePassword = false;
        await users.UpdateAsync(user);
        var notice = outbox.EnqueuePasswordChangedNotice(user, HttpContext.Connection.RemoteIpAddress?.ToString());
        await audit.WriteAsync(AuditService.Actions.PasswordChanged, target: user.UserName,
            detail: "ostatní relace odhlášeny; " + (notice is null ? "upozornění e-mailem neodesláno (účet nemá e-mail)" : "upozornění e-mailem zařazeno"));
        if (notice is not null) signal.Notify();
        await signIn.RefreshSignInAsync(user);
        MustChange = false;
        Changed = true;
        return Page();
    }

    private static string Translate(IdentityError e) => e.Code switch
    {
        "PasswordMismatch" => "Současné heslo není správné.",
        _ when e.Code.StartsWith("Zokb", StringComparison.Ordinal) => e.Description,   // české texty pravidel ZoKB
        _ => "Heslo nelze změnit: " + e.Description,
    };
}
