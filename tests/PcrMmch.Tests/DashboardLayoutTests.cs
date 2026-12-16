using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Tests;

/// <summary>Přehledy 0.9.3: skupiny pod nadpisem, mřížka 4 klikacích dlaždic bez řady tlačítek, úložiště v levém panelu.</summary>
public class DashboardLayoutTests(FreeSpaceAppFactory app) : IClassFixture<FreeSpaceAppFactory>
{
    private static int At(string html, string id)
    {
        var i = html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        Assert.True(i >= 0, $"Chybí prvek #{id}");
        return i;
    }

    private static int Count(string html, string s) => (html.Length - html.Replace(s, "").Length) / s.Length;

    [Fact]
    public async Task Prehled_MMCH_ma_skupiny_v_hlavicce_ctyri_dlazdice_a_uloziste_v_panelu()
    {
        await app.SubmittedCaseAsync(received: false);
        app.FreeSpace.Bytes = 10L * 1024 * 1024 * 1024;
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync("mmch.dash", Roles.Mmch));
        var html = await mmch.GetStringAsync("/");

        // Úvodní řádek zmizel, skupiny drobně pod nadpisem v hlavičce (před obsahem).
        Assert.DoesNotContain("zabezpečená evidence", html);
        Assert.DoesNotContain("vidíte případy těchto", html);
        Assert.Contains("<p class=\"page-sub\" id=\"podtitulek\">Vaše skupiny: ", html);
        Assert.True(At(html, "podtitulek") < html.IndexOf("id=\"content\"", StringComparison.Ordinal));

        // Čtyři klikací dlaždice v jedné mřížce, pak seznam; žádná řada tlačítek.
        Assert.True(At(html, "pocty") < At(html, "posledni-pripady"));
        Assert.Equal(4, Count(html, "<a class=\"dash-tile"));
        foreach (var id in new[] { "dlazdice-neprevzate", "dlazdice-prevzate", "dlazdice-celkem", "karta-k-vymazu" })
            Assert.Matches($"<a class=\"dash-tile[^\"]*\" href=\"[^\"]+\" id=\"{id}\"", html);
        Assert.DoesNotContain("rychle-akce", html);
        Assert.DoesNotContain("action-row", html);
        // Rozpad podle druhu jen drobným textem, bez štítků.
        Assert.Matches(@"<small id=""pocty-druhu""><span class=""nowrap"">Dopravní \d+</span> · <span class=""nowrap"">Obecný a ostatní \d+</span> · <span class=""nowrap"">Neurčeno \d+</span></small>", html);
        // K výmazu: zvýraznění jen při nenulové hodnotě (fixture je sdílená, hodnota závisí na pořadí testů).
        var shred = System.Text.RegularExpressions.Regex.Match(html, @"<a class=""(dash-tile[^""]*)"" href=""[^""]+"" id=""karta-k-vymazu""><b>(\d+)</b>");
        Assert.True(shred.Success);
        Assert.Equal(shred.Groups[2].Value == "0", shred.Groups[1].Value == "dash-tile");

        // Úložiště v levém panelu nad verzí.
        Assert.True(At(html, "uloziste") < html.IndexOf("class=\"app-version\"", StringComparison.Ordinal));
        Assert.True(At(html, "uloziste") < html.IndexOf("id=\"content\"", StringComparison.Ordinal));
        Assert.Matches(@"Úložiště <b class=""nowrap"">[0-9,]+ (MB|GB|TB) / [0-9,]+ (MB|GB|TB) \([0-9,]+ %\)</b>", html);
        Assert.Contains("<progress class=\"storage-bar\"", html);
        Assert.DoesNotContain("storage-warn", html);
        Assert.DoesNotContain("Pravidla přístupu", html);   // v nápovědě
        Assert.DoesNotContain("style=", html);              // CSP bez inline stylů

        // Úložiště je v panelu i na dalších stránkách MMCH.
        Assert.Contains("id=\"uloziste\"", await mmch.GetStringAsync("/Mmch/Cases"));

        var help = await mmch.GetStringAsync("/Napoveda");
        Assert.Contains("id=\"pravidla-pristupu\"", help);
        Assert.Contains("id=\"skartace\"", help);

        // Nad 80 % varovná barva.
        app.FreeSpace.Bytes = app.FreeSpace.UsedBytes() + 1024;
        Assert.Contains("side-storage storage-warn", await mmch.GetStringAsync("/"));
    }

    [Fact]
    public async Task Prehled_MMCH_zvyrazni_k_vymazu_jen_pri_nenulove_hodnote()
    {
        await app.SubmittedCaseAsync(received: true, shredDate: AppTime.Today(TimeProvider.System).AddDays(10));
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync("mmch.dash.vymaz", Roles.Mmch));
        var html = await mmch.GetStringAsync("/");
        Assert.Matches(@"<a class=""dash-tile dash-tile-attention"" href=""[^""]+"" id=""karta-k-vymazu""><b>[1-9]\d*</b>", html);
    }

    [Fact]
    public async Task Prehled_PCR_ma_ctyri_dlazdice_bez_tlacitek_a_bez_uloziste()
    {
        var (_, client, _) = await app.ReadyDraftAsync(files: 1);
        var html = await client.GetStringAsync("/");
        Assert.DoesNotContain("Založení, kontrola a bezpečné odesílání", html);
        Assert.True(At(html, "pocty") < At(html, "posledni-pripady"));
        Assert.Equal(4, Count(html, "<a class=\"dash-tile"));
        Assert.DoesNotContain("rychle-akce", html);
        Assert.DoesNotContain("uloziste", html);
        Assert.DoesNotContain("podtitulek", html);
        Assert.Contains($"href=\"{Navigation.PcrNewCase}\"", html);   // Nové předání zůstává v levém menu
    }
}
