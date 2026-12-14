using System.ComponentModel.DataAnnotations;
using PcrMmch.Web.Services.Admin;

namespace PcrMmch.Web.Pages.Admin.Users;

public class UserInput
{
    [Required(ErrorMessage = "Vyplňte celé jméno.")]
    [StringLength(UserAdminService.FullNameMax, ErrorMessage = "Jméno může mít nejvýše {1} znaků.")]
    [Display(Name = "Celé jméno")]
    public string FullName { get; set; } = "";

    [EmailAddress(ErrorMessage = "Neplatná e-mailová adresa.")]
    [StringLength(256)]
    [Display(Name = "E-mail (volitelný)")]
    public string? Email { get; set; }

    [Required(ErrorMessage = "Zvolte roli.")]
    [Display(Name = "Role")]
    public string Role { get; set; } = Domain.Roles.Pcr;
}
