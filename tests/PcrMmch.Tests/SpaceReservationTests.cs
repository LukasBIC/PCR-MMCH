using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests;

/// <summary>S4: volné místo musí pokrýt i běžící uploady v jiných případech (jinak by zaplnily disk i s databází).</summary>
public class SpaceReservationTests(FreeSpaceAppFactory app) : IClassFixture<FreeSpaceAppFactory>
{
    private const long MB = 1024 * 1024;
    private const long MinFree = 10 * MB; // Storage:MinFreeSpaceMb ve FreeSpaceAppFactory

    private async Task<Attachment> RunningUploadAsync(long declaredBytes)
    {
        var other = await app.CreateUserAsync("rezervace." + Guid.NewGuid().ToString("N")[..6], Roles.Pcr);
        var c = await app.SeedCaseAsync(other, CaseStatus.Draft, AttachmentStatus.Uploading);
        return await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var a = await db.Attachments.SingleAsync(x => x.CaseId == c.Id);
            a.DeclaredSize = declaredBytes;
            await db.SaveChangesAsync();
            return a;
        });
    }

    private Task RemoveAsync(Attachment a) => app.WithScopeAsync<int>(async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        db.Attachments.Remove(await db.Attachments.SingleAsync(x => x.Id == a.Id));
        return await db.SaveChangesAsync();
    });

    private UploadService Uploads => app.Services.CreateScope().ServiceProvider.GetRequiredService<UploadService>();

    /// <summary>Nastaví kapacitu tak, aby nad rezervou zbylo právě <paramref name="headroom"/> bajtů.</summary>
    private void SetHeadroom(long headroom) => app.FreeSpace.Bytes = app.FreeSpace.UsedBytes() + MinFree + headroom;

    [Fact]
    public async Task Bezici_upload_v_jinem_pripadu_snizi_dostupne_misto()
    {
        var user = await app.CreateUserAsync("rezervace.pcr", Roles.Pcr);
        var client = await app.LoggedInAsync(user);
        var c = await app.SeedCaseAsync(user);
        var video = FakeVideo.Mp4();
        SetHeadroom(50 * MB);

        // Bez běžících uploadů se 64 kB vejde.
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "a.mp4", video)).StatusCode);

        // Běžící upload jinde ohlásil 50 MB a nic ještě nezapsal → pro nový soubor nezbývá místo nad rezervou.
        SetHeadroom(50 * MB);
        var running = await RunningUploadAsync(50 * MB);
        Assert.Equal(50 * MB, await Uploads.ReservedBytesAsync());
        Assert.Equal((HttpStatusCode)507, (await client.UploadAsync(c.Id, "b.mp4", video)).StatusCode);

        // Zapsaná část dočasného souboru se do rezervy nepočítá dvakrát (už ubrala volné místo).
        await using (var fs = File.Create(Uploads.TempPath(running.Id)))
            fs.SetLength(20 * MB);
        Assert.Equal(30 * MB, await Uploads.ReservedBytesAsync());
        Assert.Equal((HttpStatusCode)507, (await client.UploadAsync(c.Id, "c.mp4", video)).StatusCode);

        // Po dokončení/úklidu běžícího uploadu je místo zase k dispozici.
        File.Delete(Uploads.TempPath(running.Id));
        await RemoveAsync(running);
        Assert.Equal(0, await Uploads.ReservedBytesAsync());
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "d.mp4", video)).StatusCode);
    }

    [Fact]
    public async Task Soubezne_uploady_neprekroci_rezervu()
    {
        // Nad rezervou zbývá místo na 2,5 souboru; 6 souběžných uploadů do různých případů → projdou nejvýš 2.
        // Zpoždění při zjišťování volného místa rozšíří okno, ve kterém by se bez zámku rezervace „předběhly“.
        var user = await app.CreateUserAsync("rezervace.soubeh", Roles.Pcr);
        var cases = new List<Case>();
        for (var i = 0; i < 6; i++) cases.Add(await app.SeedCaseAsync(user));
        var client = await app.LoggedInAsync(user);
        var video = FakeVideo.Mp4();
        SetHeadroom(video.Length * 5 / 2);
        app.FreeSpace.Delay = TimeSpan.FromMilliseconds(150);
        try
        {
            var results = await Task.WhenAll(cases.Select(c => client.UploadAsync(c.Id, "soubeh.mp4", video)));
            Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.Created or (HttpStatusCode)507, r.StatusCode.ToString()));
            Assert.Equal(2, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        }
        finally
        {
            app.FreeSpace.Delay = TimeSpan.Zero;
        }
    }
}
