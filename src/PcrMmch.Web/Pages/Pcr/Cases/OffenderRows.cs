using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages.Pcr.Cases;

/// <summary>Přidání / odebrání řádku přestupce ve formuláři (bez JavaScriptu – odeslání formuláře, nic se neukládá).</summary>
public static class OffenderRows
{
    public static void Add(CaseInput input)
    {
        if (input.Offenders.Count == 0) input.Offenders.Add(new());
        if (input.Offenders.Count < CaseRules.OffendersMax) input.Offenders.Add(new());
    }

    public static void Remove(CaseInput input, int index)
    {
        if (index >= 0 && index < input.Offenders.Count) input.Offenders.RemoveAt(index);
        if (input.Offenders.Count == 0) input.Offenders.Add(new());
    }
}
