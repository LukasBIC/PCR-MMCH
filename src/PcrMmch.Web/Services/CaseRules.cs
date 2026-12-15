using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>Pravidla pro údaje případu a připravenost k odeslání (sdílí průvodce i budoucí odeslání).</summary>
public static class CaseRules
{
    public const int CaseNumberMax = 100, TitleMax = 300, OffenderMax = 1000, DescriptionMax = 4000;
    /// <summary>Jak daleko dopředu smí být rok skartace (ochrana proti překlepům typu 20310).</summary>
    public const int MaxYearsAhead = 100;

    /// <summary>Horní mez pro úpravu roku skartace pracovníkem MMCH.</summary>
    public const int MmchMaxYearsAhead = 50;

    public static string? ValidateShredYear(int year, int currentYear, int maxYearsAhead = MaxYearsAhead) =>
        year < currentYear ? $"Rok skartace nesmí být v minulosti (nejdříve {currentYear})."
        : year > currentYear + maxYearsAhead ? $"Rok skartace může být nejpozději {currentYear + maxYearsAhead}."
        : null;

    /// <summary>Důvody, proč případ zatím nejde odeslat. Prázdný seznam = připraveno.</summary>
    public static IReadOnlyList<string> SubmissionProblems(Case c, int currentYear)
    {
        var problems = new List<string>();
        if (c.Status != CaseStatus.Draft)
            problems.Add("Případ už byl odeslán.");
        if (string.IsNullOrWhiteSpace(c.CaseNumber) || string.IsNullOrWhiteSpace(c.Title) || string.IsNullOrWhiteSpace(c.OffenderInfo))
            problems.Add("Doplňte číslo jednací, název případu a přestupce.");
        if (c.OffenseKind is not (OffenseKind.Traffic or OffenseKind.General))
            problems.Add("Zvolte druh přestupku (dopravní / obecný) v kroku 1.");
        if (ValidateShredYear(c.ShredYear, currentYear) is { } yearError)
            problems.Add(yearError);

        var active = c.Attachments.Where(a => a.Status != AttachmentStatus.Failed).ToList();
        if (active.Count(a => a.Status == AttachmentStatus.Complete) == 0)
            problems.Add("Přiložte alespoň jeden videozáznam.");
        if (active.Any(a => a.Status == AttachmentStatus.Uploading))
            problems.Add("Některý videozáznam se ještě nahrává. Počkejte na dokončení nebo nahrávání zrušte.");
        return problems;
    }
}
