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

    /// <summary>Útvar z číselníku (Útvary PČR). U uživatelů PČR určuje i viditelnost případů útvaru.</summary>
    [Display(Name = "Útvar")]
    public Guid? UnitId { get; set; }

    [StringLength(UserAdminService.ServiceNumberMax, ErrorMessage = "Služební číslo může mít nejvýše {1} znaků.")]
    [Display(Name = "Služební číslo (volitelné)")]
    public string? ServiceNumber { get; set; }

    [StringLength(UserAdminService.PhoneMax, ErrorMessage = "Telefon může mít nejvýše {1} znaků.")]
    [RegularExpression(@"^[0-9+()/ \-]*$", ErrorMessage = "Telefon smí obsahovat jen číslice, mezery a znaky + ( ) / -.")]
    [Display(Name = "Telefon (volitelný)")]
    public string? Phone { get; set; }

    public UserProfile Profile => new(UnitId, ServiceNumber, Phone);

    /// <summary>Skupina MMCH „Dopravní přestupky“ (jen pro roli MMCH).</summary>
    public bool GroupTraffic { get; set; }
    /// <summary>Skupina MMCH „Obecné a ostatní přestupky“ (jen pro roli MMCH).</summary>
    public bool GroupGeneral { get; set; }

    public Domain.MmchGroups Groups =>
        (GroupTraffic ? Domain.MmchGroups.Traffic : 0) | (GroupGeneral ? Domain.MmchGroups.General : 0);

    [Required(ErrorMessage = "Zvolte roli.")]
    [Display(Name = "Role")]
    public string Role { get; set; } = Domain.Roles.Pcr;
}
