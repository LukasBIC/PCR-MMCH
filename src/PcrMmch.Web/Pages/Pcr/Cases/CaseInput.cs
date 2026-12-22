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
        if (Offenders.Count > CaseRules.OffendersMax)
            yield return new ValidationResult($"Případ může mít nejvýše {CaseRules.OffendersMax} přestupců.", [nameof(Offenders)]);
    }

    [Required(ErrorMessage = "Zadejte číslo jednací.")]
    [StringLength(CaseRules.CaseNumberMax, ErrorMessage = "Číslo jednací může mít nejvýše {1} znaků.")]
    [Display(Name = "Číslo jednací (ČJ)")]
    public string CaseNumber { get; set; } = "";

    [Required(ErrorMessage = "Zadejte název případu.")]
    [StringLength(CaseRules.TitleMax, ErrorMessage = "Název může mít nejvýše {1} znaků.")]
    [Display(Name = "Název případu")]
    public string Title { get; set; } = "";

    /// <summary>Přestupci (0.14.0) – alespoň jeden; prázdné řádky (bez příjmení, jména i data) se při uložení vynechají.</summary>
    public List<OffenderInput> Offenders { get; set; } = [new()];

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
        Offenders = c.OrderedOffenders.Count == 0 ? [new()]
            : c.OrderedOffenders.Select(o => new OffenderInput { Surname = o.Surname, GivenName = o.GivenName, BirthDate = o.BirthDate }).ToList(),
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
        // Přestupci: porovnání podle pořadí; do auditu jen „přestupci“ a počty, nikdy jména.
        var wanted = Normalized();
        var current = c.OrderedOffenders;
        var same = wanted.Count == current.Count && wanted.Zip(current).All(p =>
            p.First.Surname == p.Second.Surname && p.First.GivenName == p.Second.GivenName && p.First.BirthDate == p.Second.BirthDate);
        if (!same)
        {
            c.Offenders.Clear();
            for (var i = 0; i < wanted.Count; i++)
                c.Offenders.Add(new CaseOffender
                {
                    // Id nenastavovat: EF by nového přestupce (klíč s hodnotou) považoval za existující řádek (UPDATE).
                    CaseId = c.Id, Position = i,
                    Surname = wanted[i].Surname, GivenName = wanted[i].GivenName, BirthDate = wanted[i].BirthDate,
                });
            changed.Add(current.Count == wanted.Count ? "přestupci" : $"přestupci (počet {current.Count} → {wanted.Count})");
        }
        Set(nameof(Case.Description), c.Description, string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(), v => c.Description = v);
        if (OffenseKind is { } kind && c.OffenseKind != kind)
        {
            c.OffenseKind = kind;
            changed.Add(nameof(Case.OffenseKind));
        }
        return changed;
    }

    /// <summary>Oříznuté řádky bez úplně prázdných (Surname "" = chybějící příjmení, zachytí validace).</summary>
    public List<(string Surname, string? GivenName, DateOnly? BirthDate)> Normalized() => Offenders
        .Select(o => (Surname: (o.Surname ?? "").Trim(), GivenName: string.IsNullOrWhiteSpace(o.GivenName) ? null : o.GivenName.Trim(), o.BirthDate))
        .Where(o => o.Surname.Length > 0 || o.GivenName is not null || o.BirthDate is not null)
        .ToList();

    /// <summary>
    /// Kontrola přestupců (volá stránka – potřebuje dnešní datum): alespoň jeden, u každého vyplněného řádku příjmení,
    /// datum narození v mezích. Vrací (klíč pole, chyba).
    /// </summary>
    public IEnumerable<(string Key, string Error)> ValidateOffenders(DateOnly today, string prefix = "Input")
    {
        var any = false;
        for (var i = 0; i < Offenders.Count; i++)
        {
            var o = Offenders[i];
            var blank = string.IsNullOrWhiteSpace(o.Surname) && string.IsNullOrWhiteSpace(o.GivenName) && o.BirthDate is null;
            if (blank) continue;
            any = true;
            if (string.IsNullOrWhiteSpace(o.Surname))
                yield return ($"{prefix}.Offenders[{i}].Surname", "Zadejte příjmení přestupce.");
            if (o.BirthDate is { } bd && CaseRules.ValidateBirthDate(bd, today) is { } err)
                yield return ($"{prefix}.Offenders[{i}].BirthDate", err);
        }
        if (!any)
            yield return ($"{prefix}.Offenders[0].Surname", "Zadejte příjmení přestupce.");
    }
}

/// <summary>Jeden řádek přestupce ve formuláři.</summary>
public class OffenderInput
{
    [StringLength(CaseRules.OffenderSurnameMax, ErrorMessage = "Příjmení může mít nejvýše {1} znaků.")]
    [Display(Name = "Příjmení")]
    public string? Surname { get; set; }

    [StringLength(CaseRules.OffenderGivenNameMax, ErrorMessage = "Jméno může mít nejvýše {1} znaků.")]
    [Display(Name = "Jméno")]
    public string? GivenName { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Datum narození")]
    public DateOnly? BirthDate { get; set; }
}
