namespace PcrMmch.Web.Infrastructure;

/// <summary>
/// Náhledy seznamů událostí a historie (přehledy, detail uživatele, historie případu): nejvýš <see cref="Count"/> položek
/// a odkaz „Zobrazit vše“ na úplný seznam s filtrem.
/// </summary>
public static class ListPreview
{
    public const int Count = 10;
    public const string ShowAllText = "Zobrazit vše";
}
