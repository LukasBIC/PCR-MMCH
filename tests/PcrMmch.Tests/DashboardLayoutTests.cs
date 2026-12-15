using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;

namespace PcrMmch.Tests;

/// <summary>Přehledy 0.9.1: kompaktní čísla, řada akcí nad seznamem, seznam přes celou šířku, řádek úložiště.</summary>
public class DashboardLayoutTests(FreeSpaceAppFactory app) : IClassFixture<FreeSpaceAppFactory>
{
    private static int At(string html, string id)
    {
        var i = html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        Assert.True(i >= 0, $"Chybí prvek #{id}");
        return i;
    }

    [Fact]
    public async Task Prehled_MMCH_ma_kompaktni_cisla_akce_nad_seznamem_a_radek_uloziste()
    {
        await app.SubmittedCaseAsync(received: false);
        app.FreeSpace.Bytes = 10L * 1024 * 1024 * 1024;
        var mmch = await app.LoggedInAsync(await app.CreateUserAsync("mmch.dash", Roles.Mmch));
        var html = await mmch.GetStringAsync("/");

        Assert.True(At(html, "pocty") < At(html, "uloziste"));
        Assert.True(At(html, "uloziste") < At(html, "rychle-akce"));
        Assert.True(At(html, "rychle-akce") < At(html, "posledni-pripady"));
        Assert.Contains("karta-k-vymazu", html);
        Assert.Matches(@"Úložiště: <b>[^<]+</b> obsazeno · [^<]+ volné · [0-9,]+ %", html);
        Assert.Contains("<progress class=\"storage-bar\"", html);
        Assert.DoesNotContain("storage-warning", html);
        Assert.DoesNotContain("Obsazené úložiště", html);
        Assert.DoesNotContain("Pravidla přístupu", html);   // přesunuto do nápovědy
        Assert.DoesNotContain("split-dash", html); Assert.DoesNotContain("quick-list", html);
        Assert.DoesNotContain("style=", html);              // CSP bez inline stylů

        var help = await mmch.GetStringAsync("/Napoveda");
        Assert.Contains("id=\"pravidla-pristupu\"", help);
        Assert.Contains("id=\"skartace\"", help);

        // Nad 80 % varování.
        app.FreeSpace.Bytes = app.FreeSpace.UsedBytes() + 1024;
        Assert.Contains("storage-warning", await mmch.GetStringAsync("/"));
    }

    [Fact]
    public async Task Prehled_PCR_ma_kompaktni_cisla_a_akce_nad_seznamem()
    {
        var (_, client, _) = await app.ReadyDraftAsync(files: 1);
        var html = await client.GetStringAsync("/");
        Assert.True(At(html, "pocty") < At(html, "rychle-akce"));
        Assert.True(At(html, "rychle-akce") < At(html, "posledni-pripady"));
        Assert.Contains("mini-stat", html);
        Assert.DoesNotContain("uloziste", html);
        Assert.DoesNotContain("split-dash", html); Assert.DoesNotContain("quick-list", html);
    }
}
