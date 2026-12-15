using System.Net;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using UglyToad.PdfPig;

namespace PcrMmch.Tests;

/// <summary>Krátký odkaz z QR kódu (/p/&lt;číslo předání&gt;): přihlášení, přesměrování podle role a oprávnění, jinak 404.</summary>
public class ShortLinkTests(MailPickupAppFactory app) : IClassFixture<MailPickupAppFactory>
{
    private async Task<(Case Case, Handover Handover, AppUser Pcr)> SubmittedAsync(OffenseKind kind = OffenseKind.Traffic)
    {
        var pcrUser = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var pcr = await app.LoggedInAsync(pcrUser);
        var c = await app.SeedCaseAsync(pcrUser, kind);
        Assert.Equal(HttpStatusCode.Created, (await pcr.UploadAsync(c.Id, "kamera.mp4", SyntheticMedia.Mp4(5))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await pcr.SubmitAsync(c.Id)).StatusCode);
        var h = await app.Db(db => db.Handovers.AsNoTracking().SingleAsync(x => x.CaseId == c.Id));
        return (c, h, pcrUser);
    }

    [Fact]
    public async Task QR_v_protokolu_vede_na_kratky_odkaz_ktery_presmeruje_MMCH_na_detail()
    {
        var (c, h, pcrUser) = await SubmittedAsync();
        var protocol = await File.ReadAllBytesAsync(Path.Combine(app.StorageRoot, h.ProtocolStorageKey));
        var url = QrReadabilityTests.Decode(protocol)?.Text;
        Assert.Equal($"https://pcr-mmch.example.invalid/p/{h.Number}", url);
        var path = new Uri(url!).AbsolutePath;

        // Nepřihlášený → přihlášení s návratem na krátký odkaz.
        var anon = await app.CreateBrowser().GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, anon.StatusCode);
        Assert.Contains("/Account/Login", anon.Headers.Location!.OriginalString);
        Assert.Contains(Uri.EscapeDataString(path), anon.Headers.Location.OriginalString);

        var mmch = await app.LoggedInAsync(await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch));
        var r = await mmch.GetAsync(path.ToLowerInvariant());     // na velikosti písmen nezáleží
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal($"/Mmch/Cases/{c.Id}", r.Headers.Location!.OriginalString);

        // Autor z PČR (Access:PcrCanViewAfterSubmit=true) → detail PČR.
        var pcr = await app.LoggedInAsync(pcrUser);
        r = await pcr.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal($"/Pcr/Cases/{c.Id}", r.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Bez_opravneni_i_neexistujici_cislo_vrati_404()
    {
        var (_, h, _) = await SubmittedAsync(OffenseKind.Traffic);
        // MMCH jen ze skupiny obecných přestupků nevidí dopravní případ.
        var general = await app.LoggedInAsync(await app.CreateUserAsync($"mmch.{Guid.NewGuid():N}"[..20], Roles.Mmch, groups: MmchGroups.General));
        Assert.Equal(HttpStatusCode.NotFound, (await general.GetAsync($"/p/{h.Number}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await general.GetAsync("/p/PRE-2026-999999")).StatusCode);
        // Jiný uživatel PČR (výchozí viditelnost Own) a admin.
        var otherPcr = await app.LoggedInAsync(await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr));
        Assert.Equal(HttpStatusCode.NotFound, (await otherPcr.GetAsync($"/p/{h.Number}")).StatusCode);
        var admin = await app.LoggedInAsync(await app.CreateUserAsync($"adm.{Guid.NewGuid():N}"[..20], Roles.Admin));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/p/{h.Number}")).StatusCode);
    }
}
