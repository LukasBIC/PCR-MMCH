using System.ComponentModel.DataAnnotations;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Údaje případu z kroku 1 průvodce (založení i úprava).</summary>
public class CaseInput : IValidatableObject
{
    /// <summary>Druh přestupku – povinná volba bez výchozí hodnoty (Dopravní / Obecný a ostatní).</summary>
    [Required(ErrorMessage = "Zvolte druh přestupku.")]
    [Display(Name = "Druh přestupku")]
    public OffenseKind? OffenseKind { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (OffenseKind is { } k && k is not (Domain.OffenseKind.Traffic or Domain.OffenseKind.General))
            yield return new ValidationResult("Zvolte druh přestupku.", [nameof(OffenseKind)]);
    }

    [Required(ErrorMessage = "Zadejte číslo jednací.")]
    [StringLength(CaseRules.CaseNumberMax, ErrorMessage = "Číslo jednací může mít nejvýše {1} znaků.")]
    [Display(Name = "Číslo jednací (ČJ)")]
    public string CaseNumber { get; set; } = "";

    [Required(ErrorMessage = "Zadejte název případu.")]
    [StringLength(CaseRules.TitleMax, ErrorMessage = "Název může mít nejvýše {1} znaků.")]
    [Display(Name = "Název případu")]
    public string Title { get; set; } = "";

    [Required(ErrorMessage = "Zadejte příjmení přestupce.")]
    [StringLength(CaseRules.OffenderSurnameMax, ErrorMessage = "Příjmení může mít nejvýše {1} znaků.")]
    [Display(Name = "Příjmení")]
    public string OffenderSurname { get; set; } = "";

    [StringLength(CaseRules.OffenderGivenNameMax, ErrorMessage = "Jméno může mít nejvýše {1} znaků.")]
    [Display(Name = "Jméno")]
    public string? OffenderGivenName { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Datum narození")]
    public DateOnly? OffenderBirthDate { get; set; }

    [StringLength(CaseRules.DescriptionMax, ErrorMessage = "Popis může mít nejvýše {1} znaků.")]
    [Display(Name = "Popis případu")]
    public string? Description { get; set; }

    /// <summary>Verze řádku (xmin) z okamžiku načtení formuláře – ochrana proti přepsání cizí změny.</summary>
    public uint Version { get; set; }

    public static CaseInput From(Case c, uint version) => new()
    {
        CaseNumber = c.CaseNumber,
        OffenseKind = c.OffenseKind == Domain.OffenseKind.Unspecified ? null : c.OffenseKind,
        Title = c.Title,
        OffenderSurname = c.OffenderSurname,
        OffenderGivenName = c.OffenderGivenName,
        OffenderBirthDate = c.OffenderBirthDate,
        Description = c.Description,
        Version = version,
    };

    /// <summary>Zapíše oříznuté hodnoty do případu a vrátí názvy změněných polí (bez hodnot – ty nepatří do auditu).</summary>
    public List<string> ApplyTo(Case c)
    {
        var changed = new List<string>();
        void Set(string name, string? current, string? value, Action<string?> assign)
        {
            if (!string.Equals(current ?? "", value ?? "", StringComparison.Ordinal))
            {
                assign(value);
                changed.Add(name);
            }
        }
        Set(nameof(Case.CaseNumber), c.CaseNumber, CaseNumber.Trim(), v => c.CaseNumber = v!);
        Set(nameof(Case.Title), c.Title, Title.Trim(), v => c.Title = v!);
        Set(nameof(Case.OffenderSurname), c.OffenderSurname, OffenderSurname.Trim(), v => c.OffenderSurname = v!);
        Set(nameof(Case.OffenderGivenName), c.OffenderGivenName, string.IsNullOrWhiteSpace(OffenderGivenName) ? null : OffenderGivenName.Trim(), v => c.OffenderGivenName = v);
        if (c.OffenderBirthDate != OffenderBirthDate)
        {
            c.OffenderBirthDate = OffenderBirthDate;
            changed.Add(nameof(Case.OffenderBirthDate));
        }
        Set(nameof(Case.Description), c.Description, string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(), v => c.Description = v);
        if (OffenseKind is { } kind && c.OffenseKind != kind)
        {
            c.OffenseKind = kind;
            changed.Add(nameof(Case.OffenseKind));
        }
        return changed;
    }
}
