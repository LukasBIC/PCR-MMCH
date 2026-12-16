using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>Pravidla pro údaje případu a připravenost k odeslání (sdílí průvodce i odeslání).</summary>
public static class CaseRules
{
    public const int CaseNumberMax = 100, TitleMax = 300, DescriptionMax = 4000;
    /// <summary>Příjmení a jméno přestupce ve formuláři.</summary>
    public const int OffenderSurnameMax = 100, OffenderGivenNameMax = 100;
    /// <summary>
    /// Délka sloupce příjmení: migrace 0.10.0 v něm u nejasných starých záznamů ponechala celý původní text (až 1000 znaků).
    /// </summary>
    public const int OffenderSurnameColumnMax = 1000;

    /// <summary>Horní mez data skartace při změně pracovníkem MMCH (ochrana proti překlepům).</summary>
    public const int MmchMaxYearsAhead = 50;

    /// <summary>Nové datum skartace (MMCH): nejdříve zítra, nejpozději za <see cref="MmchMaxYearsAhead"/> let.</summary>
    public static string? ValidateShredDate(DateOnly date, DateOnly today) =>
        date <= today ? $"Datum skartace musí být v budoucnosti (nejdříve {Infrastructure.AppTime.FormatDate(today.AddDays(1))})."
        : date > today.AddYears(MmchMaxYearsAhead) ? $"Datum skartace může být nejpozději {Infrastructure.AppTime.FormatDate(today.AddYears(MmchMaxYearsAhead))}."
        : null;

    /// <summary>Datum narození: ne v budoucnosti a ne před rokem 1900.</summary>
    public static string? ValidateBirthDate(DateOnly date, DateOnly today) =>
        date > today ? "Datum narození nesmí být v budoucnosti."
        : date.Year < 1900 ? "Zkontrolujte datum narození (rok nejdříve 1900)."
        : null;

    /// <summary>Důvody, proč případ zatím nejde odeslat. Prázdný seznam = připraveno.</summary>
    public static IReadOnlyList<string> SubmissionProblems(Case c)
    {
        var problems = new List<string>();
        if (c.Status != CaseStatus.Draft)
            problems.Add("Případ už byl odeslán.");
        if (string.IsNullOrWhiteSpace(c.CaseNumber) || string.IsNullOrWhiteSpace(c.Title) || string.IsNullOrWhiteSpace(c.OffenderSurname))
            problems.Add("Doplňte číslo jednací, název případu a příjmení přestupce.");
        if (c.OffenseKind is not (OffenseKind.Traffic or OffenseKind.General))
            problems.Add($"Zvolte druh přestupku (dopravní / {Infrastructure.CaseDisplay.GeneralLabel.ToLower(Infrastructure.AppTime.Culture)}) v kroku 1.");

        var active = c.Attachments.Where(a => a.Status != AttachmentStatus.Failed).ToList();
        if (active.Count(a => a.Status == AttachmentStatus.Complete) == 0)
            problems.Add("Přiložte alespoň jeden videozáznam.");
        if (active.Any(a => a.Status == AttachmentStatus.Uploading))
            problems.Add("Některý videozáznam se ještě nahrává. Počkejte na dokončení nebo nahrávání zrušte.");
        return problems;
    }
}
