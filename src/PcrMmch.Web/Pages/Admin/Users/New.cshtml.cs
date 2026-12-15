using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin.Users;

public class NewModel(UserAdminService service) : PageModel
{
    [BindProperty] public UserInput Input { get; set; } = new();

    [BindProperty, Required(ErrorMessage = "Vyplňte přihlašovací jméno.")]
    [StringLength(64, MinimumLength = 3, ErrorMessage = "Přihlašovací jméno musí mít {2} až {1} znaků.")]
    [RegularExpression(@"^[A-Za-z0-9._\-]+$", ErrorMessage = "Přihlašovací jméno smí obsahovat jen písmena bez diakritiky, číslice, tečku, pomlčku a podtržítko.")]
    [Display(Name = "Přihlašovací jméno")]
    public string UserName { get; set; } = "";

    /// <summary>Dočasné heslo – zobrazí se jen v odpovědi na založení, nikam se neukládá ani neloguje.</summary>
    public string? TemporaryPassword { get; private set; }
    public Guid? CreatedId { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var r = await service.CreateAsync(UserName, Input.FullName, Input.Email, Input.Role, Input.Profile, Input.Groups);
        if (!r.Ok)
        {
            ModelState.AddModelError("", r.Error!);
            return Page();
        }
        TemporaryPassword = r.TemporaryPassword;
        CreatedId = r.UserId;
        return Page();
    }
}
