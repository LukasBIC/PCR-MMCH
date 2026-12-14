using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Account;

public class ChangePasswordModel(UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditService audit) : PageModel
{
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
        [StringLength(256, MinimumLength = 12, ErrorMessage = "Nové heslo musí mít alespoň 12 znaků.")]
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
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        MustChange = user.MustChangePassword;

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

        user.MustChangePassword = false;
        await users.UpdateAsync(user);
        await audit.WriteAsync(AuditService.Actions.PasswordChanged, target: user.UserName);
        await signIn.RefreshSignInAsync(user);
        MustChange = false;
        Changed = true;
        return Page();
    }

    private static string Translate(IdentityError e) => e.Code switch
    {
        "PasswordMismatch" => "Současné heslo není správné.",
        "PasswordTooShort" => "Nové heslo je příliš krátké (alespoň 12 znaků).",
        "PasswordRequiresDigit" => "Nové heslo musí obsahovat číslici.",
        "PasswordRequiresLower" => "Nové heslo musí obsahovat malé písmeno.",
        "PasswordRequiresUpper" => "Nové heslo musí obsahovat velké písmeno.",
        "PasswordRequiresUniqueChars" => "Nové heslo musí obsahovat alespoň 4 různé znaky.",
        _ => "Heslo nelze změnit: " + e.Description,
    };
}
