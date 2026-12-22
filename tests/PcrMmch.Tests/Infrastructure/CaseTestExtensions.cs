using PcrMmch.Web.Domain;

namespace PcrMmch.Tests.Infrastructure;

/// <summary>
/// Zkratky pro testy: první přestupce případu. Offenders musí být načtení (SeedCaseAsync / GetCaseAsync / Include) –
/// jinak výjimka, aby test neprošel naprázdno (Contains("") je vždy pravda).
/// </summary>
public static class CaseTestExtensions
{
    extension(Case c)
    {
        private CaseOffender First => c.PrimaryOffender
            ?? throw new InvalidOperationException("Test: přestupci případu nejsou načtení (chybí Include(c => c.Offenders)).");
        public string OffenderSurname => c.First.Surname;
        public string? OffenderGivenName => c.First.GivenName;
        public DateOnly? OffenderBirthDate => c.First.BirthDate;
        public string OffenderName => c.First.Name;
    }
}
