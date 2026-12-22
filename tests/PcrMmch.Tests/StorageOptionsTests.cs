using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PcrMmch.Tests.Infrastructure;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Tests;

/// <summary>Storage:AllowedExtensions – hodnota z konfigurace výchozí seznam nahrazuje, ne doplňuje.</summary>
public class StorageOptionsTests
{
    private static StorageOptions Bind(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build().GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();

    [Fact]
    public void Bez_konfigurace_plati_vychozi_seznam() =>
        Assert.Equal([".mp4", ".mov", ".avi", ".mkv", ".zip", ".dav"], Bind(("Storage:MaxFileSizeMb", "10")).AllowedExtensions);

    [Fact]
    public void Konfigurace_vychozi_seznam_nahradi()
    {
        var o = Bind(("Storage:AllowedExtensions:0", ".mp4"), ("Storage:AllowedExtensions:1", ".mov"));
        Assert.Equal([".mp4", ".mov"], o.AllowedExtensions);
        Assert.Empty(o.UnsupportedExtensions);
    }

    [Fact]
    public void Jedina_pripona_z_promenne_prostredi_a_normalizace()
    {
        // Proměnná prostředí Storage__AllowedExtensions__0=MKV (bez tečky, velkými písmeny, s mezerami).
        var o = Bind(("Storage:AllowedExtensions:0", " MKV "), ("Storage:AllowedExtensions:1", ".mkv"));
        Assert.Equal([".mkv"], o.AllowedExtensions);
    }

    [Fact]
    public void Nepodporovana_pripona_se_hlasi()
    {
        var o = Bind(("Storage:AllowedExtensions:0", ".mp4"), ("Storage:AllowedExtensions:1", ".wmv"));
        Assert.Equal([".wmv"], o.UnsupportedExtensions);
    }
}

public class OnlyMp4Factory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Storage:AllowedExtensions:0"] = ".mp4",
    };
}

/// <summary>Upload respektuje nahrazený seznam: AVI (ve výchozím seznamu) se odmítne, MP4 projde.</summary>
public class AllowedExtensionsUploadTests(OnlyMp4Factory app) : IClassFixture<OnlyMp4Factory>
{
    [Fact]
    public async Task Upload_odmitne_priponu_mimo_nastaveny_seznam()
    {
        Assert.Equal([".mp4"], app.Services.GetRequiredService<IOptions<StorageOptions>>().Value.AllowedExtensions);
        var user = await app.CreateUserAsync($"pcr.{Guid.NewGuid():N}"[..20], Roles.Pcr);
        var client = await app.LoggedInAsync(user);
        var c = await app.SeedCaseAsync(user);
        var avi = await client.UploadAsync(c.Id, "kamera.avi", FakeVideo.Avi(50_000));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, avi.StatusCode);
        Assert.Contains("Povolené jsou: .mp4.", await avi.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, (await client.UploadAsync(c.Id, "kamera.mp4", FakeVideo.Mp4(50_000))).StatusCode);
    }
}
