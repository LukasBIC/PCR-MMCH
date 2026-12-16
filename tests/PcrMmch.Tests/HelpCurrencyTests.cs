using System.Text.RegularExpressions;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Tests;

/// <summary>
/// Hlídá aktuálnost nápovědy a PDF návodů: nesmí zmiňovat zrušené nebo změněné funkce.
/// Při selhání oprav text (Pages/Napoveda/Index.cshtml, deploy/tools/navody/generate.mjs) a návody přegeneruj.
/// </summary>
public static class ObsoleteHelpText
{
    /// <summary>Zakázané formulace: (popis, vzor). Text se před kontrolou zbaví HTML značek a sjednotí mezery.</summary>
    public static readonly (string What, Regex Pattern)[] Rules =
    [
        ("PČR už nezadává rok skartace (datum = odeslání + lhůta)",
            new(@"\brok(em|u)?\s+skartace\b|\bskartační\s+rok", RegexOptions.IgnoreCase)),
        ("druh se jmenuje „Obecný a ostatní“ / skupina „Obecné a ostatní přestupky“",
            new(@"\bobecn(ý|é|ého|ém|ému|ým)\b(?!\s+a\s+ostatní)", RegexOptions.IgnoreCase)),
        ("přestupce má pole Příjmení / Jméno / Datum narození, ne jedno pole jména",
            new(@"jméno\s+a\s+příjmení\s+přestupce|jméno\s+přestupce|přestupce\s*\(jméno", RegexOptions.IgnoreCase)),
        ("MMCH mění datum skartace kalendářem bez důvodu",
            new(@"(změn\w*|upravit|upravíte)\s+(data|datum|roku|rok)\s+skartace[^.]{0,80}důvod", RegexOptions.IgnoreCase)),
        ("převzetí rok skartace neupravuje / MMCH nemění „rok“",
            new(@"rok\s+skartace\s+(změníte|upravíte)", RegexOptions.IgnoreCase)),
    ];

    /// <summary>Potvrzení o převzetí (PDF) se od 0.10.0 nevytváří – smí se zmínit jen jako zrušené nebo starší dokument.</summary>
    private static readonly Regex Receipt = new(@"potvrzení\s+o\s+převzetí|PDF\s+potvrzení|potvrzení\s+\(PDF\)", RegexOptions.IgnoreCase);
    private static readonly Regex ReceiptAllowed = new(@"nevytváří|nevytvoří|negeneruj|starší|dřívějších|do\s+verze|zrušen", RegexOptions.IgnoreCase);

    public static string Normalize(string html)
    {
        var text = Regex.Replace(html, @"<script[\s\S]*?</script>|<style[\s\S]*?</style>", " ");
        text = Regex.Replace(text, "<[^>]+>", " ");
        text = System.Net.WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"\s+", " ");
    }

    /// <summary>Nalezené zastaralé formulace (prázdné = v pořádku), s okolím pro snadné dohledání.</summary>
    public static List<string> Find(string text)
    {
        var found = new List<string>();
        foreach (var (what, pattern) in Rules)
            foreach (Match m in pattern.Matches(text))
                found.Add($"{what}: „…{Around(text, m.Index, m.Length, 60)}…“");
        foreach (Match m in Receipt.Matches(text))
            if (!ReceiptAllowed.IsMatch(Around(text, m.Index, m.Length, 120)))
                found.Add($"potvrzení o převzetí se nevytváří (jen starší dokumenty): „…{Around(text, m.Index, m.Length, 60)}…“");
        return found;
    }

    private static string Around(string text, int index, int length, int radius)
    {
        var start = Math.Max(0, index - radius);
        return text[start..Math.Min(text.Length, index + length + radius)];
    }
}

public class HelpCurrencyRulesTests
{
    [Theory]
    [InlineData("Vyplňte rok skartace případu.")]
    [InlineData("Zadejte Rok skartace (např. 2030).")]
    [InlineData("Druh přestupku: Dopravní, nebo Obecný.")]
    [InlineData("Skupina Obecné přestupky vidí jen své případy.")]
    [InlineData("Po převzetí vznikne Potvrzení o převzetí ve formátu PDF ke stažení.")]
    [InlineData("Vyplňte jméno a příjmení přestupce.")]
    [InlineData("Při změně data skartace vyplňte povinný důvod.")]
    public void Zastarala_formulace_se_najde(string text) => Assert.NotEmpty(ObsoleteHelpText.Find(text));

    [Theory]
    [InlineData("Druh přestupku: Dopravní, nebo Obecný a ostatní.")]
    [InlineData("Skupiny Dopravní přestupky a Obecné a ostatní přestupky.")]
    [InlineData("Samostatné PDF potvrzení se nevytváří.")]
    [InlineData("Potvrzení o převzetí vytvořená ve starších verzích najdete v historii.")]
    [InlineData("Datum skartace změníte výběrem nového data v kalendáři.")]
    [InlineData("Hledejte podle roku data skartace.")]
    [InlineData("U případu lze skartaci pozastavit s důvodem.")]
    public void Aktualni_formulace_projde(string text) => Assert.Empty(ObsoleteHelpText.Find(text));
}

/// <summary>Vykreslená nápověda pro všechny role i nepřihlášeného a všechny přibalené PDF návody.</summary>
public class HelpCurrencyTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Napoveda_nezminuje_zrusene_funkce()
    {
        var pages = new Dictionary<string, string> { ["nepřihlášený"] = await app.CreateBrowser().GetStringAsync("/Napoveda") };
        foreach (var role in new[] { Roles.Pcr, Roles.Mmch, Roles.Admin })
        {
            var client = await app.LoggedInAsync(await app.CreateUserAsync($"aktualnost.{role.ToLowerInvariant()}", role));
            pages[role] = await client.GetStringAsync("/Napoveda");
            Assert.Contains($"id=\"{HelpGuides.Slugs[role]}\"", pages[role]);
        }
        var problems = pages.SelectMany(p => ObsoleteHelpText.Find(ObsoleteHelpText.Normalize(p.Value)).Select(f => $"[nápověda {p.Key}] {f}")).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Theory]
    [InlineData("pcr")]
    [InlineData("mmch")]
    [InlineData("admin")]
    public void Navod_PDF_nezminuje_zrusene_funkce(string slug)
    {
        var file = Path.Combine(AppContext.BaseDirectory, HelpGuides.BundledDir, HelpGuides.FileName(slug));
        using var doc = UglyToad.PdfPig.PdfDocument.Open(file);
        var text = string.Join(" ", doc.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        var problems = ObsoleteHelpText.Find(Regex.Replace(text, @"\s+", " "));
        Assert.True(problems.Count == 0, $"navod-{slug}.pdf:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Zdroj_navodu_nezminuje_zrusene_funkce()
    {
        // Texty kroků v generátoru (jen řetězce v backtickách – komentáře a kód se nekontrolují).
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "tools", "navody", "generate.mjs"));
        var texts = string.Join(" ", Regex.Matches(src, @"`([^`]*)`").Select(m => m.Groups[1].Value));
        var problems = ObsoleteHelpText.Find(ObsoleteHelpText.Normalize(texts));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "deploy", "tools", "navody"))) return d.FullName;
        throw new InvalidOperationException("Kořen repozitáře nenalezen.");
    }
}
