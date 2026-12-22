using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Services;

namespace PcrMmch.Tests.Infrastructure;

/// <summary>
/// Dočasná databáze na skutečném PostgreSQL. Připojení k serveru (s právem CREATE DATABASE) dává
/// proměnná TEST_PG_ADMIN – nastavuje ji scripts/test.sh. Bez ní testy selžou, nepředstírají úspěch.
/// </summary>
public sealed class TestDatabase
{
    private readonly string _name = "t_" + Guid.NewGuid().ToString("N");
    private string AdminConnection =>
        Environment.GetEnvironmentVariable("TEST_PG_ADMIN")
        ?? throw new InvalidOperationException("Proměnná TEST_PG_ADMIN není nastavena – testy vyžadují PostgreSQL (spusťte scripts/test.sh).");

    public string ConnectionString { get; private set; } = "";

    public async Task CreateAsync()
    {
        await using var c = new NpgsqlConnection(AdminConnection);
        await c.OpenAsync();
        await using (var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_name}\"", c))
            await cmd.ExecuteNonQueryAsync();
        ConnectionString = new NpgsqlConnectionStringBuilder(AdminConnection) { Database = _name }.ToString();
    }

    /// <summary>Příkaz pod administrátorem testovacího serveru (mimo testovací databázi).</summary>
    public async Task AdminExecuteAsync(string sql)
    {
        await using var c = new NpgsqlConnection(AdminConnection);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DropAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var c = new NpgsqlConnection(AdminConnection);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", c);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>Aplikace nad vlastní dočasnou databází a dočasným úložištěm.</summary>
public class AppFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestPassword = "Synteticke-Heslo-2026";

    public TestDatabase Db { get; } = new();
    public string StorageRoot { get; } = Path.Combine(Path.GetTempPath(), "pcrmmch-test-" + Guid.NewGuid().ToString("N"));
    protected virtual bool ApplyMigrations => true;
    protected virtual IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", Db.ConnectionString);
        builder.UseSetting("Storage:Root", StorageRoot);
        builder.UseSetting("Security:RequireHttpsCookies", "false");
        builder.UseSetting("Notifications:BackgroundDelivery", "false");
        // Skartační úloha v testech neběží na pozadí – volá se přímo (ShredJob.RunAsync).
        builder.UseSetting("Shred:BackgroundJob", "false");
        // Testy se přihlašují mnohokrát ze stejné „adresy“; limit pokusů ověřuje vlastní továrna.
        builder.UseSetting("Security:LoginAttemptsPerWindow", "0");
        builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", "None");
        foreach (var (k, v) in ExtraSettings)
            builder.UseSetting(k, v);
    }

    public async Task InitializeAsync()
    {
        await Db.CreateAsync();
        if (ApplyMigrations)
        {
            var code = await CliCommands.RunAsync(Services, ["migrate"], TextWriter.Null, TextWriter.Null);
            if (code != 0) throw new InvalidOperationException($"migrate skončil kódem {code}");
        }
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await Db.DropAsync();
        await AfterDropAsync();
        if (Directory.Exists(StorageRoot))
            Directory.Delete(StorageRoot, recursive: true);
    }

    /// <summary>Úklid po smazání databáze (např. role na úrovni clusteru).</summary>
    protected virtual Task AfterDropAsync() => Task.CompletedTask;

    public HttpClient CreateBrowser(string baseAddress = "http://localhost") =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri(baseAddress),
        });

    /// <summary>
    /// Testovací uživatel. MMCH dostane bez udání obě skupiny (dopravní i obecné), aby stávající testy viděly případy;
    /// testy oddělení skupin předávají <paramref name="groups"/> výslovně.
    /// </summary>
    public async Task<AppUser> CreateUserAsync(string userName, string role, bool mustChangePassword = false, bool active = true,
        MmchGroups? groups = null)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser
        {
            UserName = userName,
            FullName = "Syntetický " + userName,
            IsActive = active,
            MustChangePassword = mustChangePassword,
            CreatedAt = DateTimeOffset.UtcNow,
            LockoutEnabled = true,
            MmchGroups = role == Roles.Mmch ? groups ?? (MmchGroups.Traffic | MmchGroups.General) : MmchGroups.None,
        };
        var res = await users.CreateAsync(user, TestPassword);
        Assert.True(res.Succeeded, string.Join("; ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return user;
    }

    /// <summary>Založí případ přímo v DB (syntetická data) – pro testy stavů, které UI zatím neumí vytvořit.</summary>
    public Task<Case> SeedCaseAsync(AppUser owner, CaseStatus status = CaseStatus.Draft, params AttachmentStatus[] attachments) =>
        SeedCaseAsync(owner, OffenseKind.Traffic, status, attachments);

    /// <summary>Případ daného druhu (Neurčeno = případ z doby před zavedením druhu).</summary>
    public async Task<Case> SeedCaseAsync(AppUser owner, OffenseKind kind, CaseStatus status = CaseStatus.Draft, params AttachmentStatus[] attachments)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Data.AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var unitId = await db.Users.Where(u => u.Id == owner.Id).Select(u => u.UnitId).FirstOrDefaultAsync();
        var c = new Case
        {
            Id = Guid.NewGuid(),
            PcrUnitId = unitId,
            CaseNumber = "KRPU-" + Random.Shared.Next(100000, 999999) + "/TČ-2026",
            Title = "Syntetický případ " + Guid.NewGuid().ToString("N")[..6],
            // Jen číslice – „PŘÍJMENÍ Jméno“ v zobrazení je pak jednoznačně dohledatelné.
            OffenseKind = kind,
            Status = status,
            CreatedById = owner.Id,
            CreatedAt = now,
            UpdatedAt = now,
        };
        c.Offenders.Add(new CaseOffender
        {
            Id = Guid.NewGuid(), CaseId = c.Id, Position = 0,
            Surname = "Modelová" + Random.Shared.Next(1000, 9999), GivenName = "Osoba", BirthDate = new DateOnly(1990, 1, 1),
        });
        foreach (var st in attachments)
            c.Attachments.Add(new Attachment
            {
                Id = Guid.NewGuid(),
                OriginalFileName = $"kamera_{c.Attachments.Count + 1}.mp4",
                StorageKey = "files/" + Guid.NewGuid().ToString("N"),
                ContentType = "video/mp4",
                DeclaredSize = 1_000_000,
                SizeBytes = st == AttachmentStatus.Complete ? 1_000_000 : 0,
                Sha256 = st == AttachmentStatus.Complete ? new string('a', 64) : null,
                Status = st,
                UploadedById = owner.Id,
                CreatedAt = now,
            });
        if (status != CaseStatus.Draft)
            c.Handover = new Handover
            {
                Id = Guid.NewGuid(),
                SequenceNumber = Random.Shared.Next(1, int.MaxValue),
                Number = "PRE-TEST-" + Guid.NewGuid().ToString("N")[..8],
                SubmittedAt = now,
                SubmittedById = owner.Id,
                SubmittedByName = owner.FullName,
                SnapshotJson = "{}",
            };
        db.Cases.Add(c);
        await db.SaveChangesAsync();
        return c;
    }

    public async Task<Case?> GetCaseAsync(Guid id)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Data.AppDbContext>()
            .Cases.Include(c => c.Offenders).AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<List<AuditEvent>> AuditForCaseAsync(Guid id)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Data.AppDbContext>()
            .AuditEvents.Where(a => a.CaseId == id).OrderBy(a => a.Id).ToListAsync();
    }

    public async Task<List<AuditEvent>> AuditForUserAsync(string userName)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Data.AppDbContext>().AuditEvents.AsNoTracking()
            .Where(e => e.Target == userName || e.UserName == userName).OrderBy(e => e.Id).ToListAsync();
    }

    public async Task<HttpClient> LoggedInAsync(AppUser user, string password = TestPassword)
    {
        var client = CreateBrowser();
        var res = await client.LoginAsync(user.UserName!, password);
        Assert.Equal(System.Net.HttpStatusCode.Redirect, res.StatusCode);
        return client;
    }

    public T WithScope<T>(Func<IServiceProvider, T> f)
    {
        using var scope = Services.CreateScope();
        return f(scope.ServiceProvider);
    }

    /// <summary>Útvar PČR v číselníku (syntetický název).</summary>
    public async Task<PcrUnit> CreateUnitAsync(string name)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Data.AppDbContext>();
        var unit = new PcrUnit { Id = Guid.NewGuid(), Name = name, IsActive = true, CreatedAt = DateTimeOffset.UtcNow };
        db.PcrUnits.Add(unit);
        await db.SaveChangesAsync();
        return unit;
    }

    /// <summary>Uživateli nastaví útvar (jako správce v administraci, bez auditu).</summary>
    public async Task SetUnitAsync(AppUser user, PcrUnit? unit)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PcrMmch.Web.Data.AppDbContext>();
        await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.UnitId, unit == null ? null : unit.Id).SetProperty(u => u.Unit, unit == null ? null : unit.Name));
    }

    /// <summary>Scope zůstane platný, dokud se asynchronní operace nedokončí.</summary>
    public async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> f)
    {
        using var scope = Services.CreateScope();
        return await f(scope.ServiceProvider);
    }
}

public static class BrowserExtensions
{
    private static readonly Regex TokenRx = new("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");

    public static async Task<string> GetTokenAsync(this HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var m = TokenRx.Match(html);
        Assert.True(m.Success, $"Stránka {url} neobsahuje antiforgery token.");
        return m.Groups[1].Value;
    }

    public static async Task<HttpResponseMessage> PostFormAsync(this HttpClient client, string url, Dictionary<string, string> fields, string? tokenFrom = null)
    {
        fields["__RequestVerificationToken"] = await client.GetTokenAsync(tokenFrom ?? url);
        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public static Task<HttpResponseMessage> LoginAsync(this HttpClient client, string userName, string password = AppFactory.TestPassword) =>
        client.PostFormAsync("/Account/Login", new() { ["Input.UserName"] = userName, ["Input.Password"] = password });
}

/// <summary>Aplikace nad prázdnou databází bez migrací (kontrola, že se migrace nespouští automaticky).</summary>
public class UnmigratedAppFactory : AppFactory
{
    protected override bool ApplyMigrations => false;
}

/// <summary>Access:PcrVisibility=Organization – PČR vidí případy celé organizace.</summary>
public class OrganizationVisibilityAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings =>
        new Dictionary<string, string?> { ["Access:PcrVisibility"] = "Organization" };
}

/// <summary>Access:PcrCanViewAfterSubmit=false – PČR po odeslání případ nevidí.</summary>
public class NoViewAfterSubmitAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings =>
        new Dictionary<string, string?> { ["Access:PcrCanViewAfterSubmit"] = "false" };
}

/// <summary>Malé limity uploadu (1 MB na soubor, 2 MB na případ) pro testy limitů.</summary>
public class SmallLimitsAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Storage:MaxFileSizeMb"] = "1", ["Storage:MaxCaseSizeMb"] = "2",
    };
}

/// <summary>Požadavek na volné místo, který nelze splnit – simulace plného disku.</summary>
public class NoFreeSpaceAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Storage:MinFreeSpaceMb"] = "1000000000",
    };
}

/// <summary>Avíza do adresáře .eml (Pickup) s nastaveným příjemcem a veřejnou adresou.</summary>
public class MailPickupAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Smtp:Mode"] = "Pickup",
        ["Notifications:Recipients:0"] = "mmch-avizo@example.invalid; mmch-druhy@example.invalid",
        ["Notifications:PublicBaseUrl"] = "https://pcr-mmch.example.invalid/",
    };
}

/// <summary>Jiné město: copyright, logo a názvy organizací z konfigurace.</summary>
public class OtherCityAppFactory : AppFactory
{
    private readonly string logoPath = Path.Combine(Path.GetTempPath(), "pcrmmch-logo-" + Guid.NewGuid().ToString("N") + ".svg");

    public OtherCityAppFactory() =>
        File.WriteAllText(logoPath, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\" aria-label=\"Syntetický znak\"><rect width=\"10\" height=\"10\"/></svg>");

    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Branding:Copyright"] = "© Syntetické město 2027",
        ["Branding:LogoPath"] = logoPath,
        ["Branding:SenderNameCompact"] = "Policie Synt",
        ["Branding:RecipientName"] = "Magistrát Syntetického města",
    };

    protected override async Task AfterDropAsync()
    {
        File.Delete(logoPath);
        await base.AfterDropAsync();
    }
}

/// <summary>Skartace zapnutá (SHRED_ENABLED=true) v režimu jednoho účtu; úloha se v testech volá přímo.</summary>
/// <summary>Viditelnost PČR podle útvaru (Access:PcrVisibility=Unit, 0.12.1).</summary>
public class UnitVisibilityAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Access:PcrVisibility"] = "Unit",
    };
}

public class ShredAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Shred:Enabled"] = "true",
        // Týdenní souhrn „dnes“, ať ho test zastihne.
        ["Shred:DigestDay"] = PcrMmch.Web.Infrastructure.AppTime.ToLocal(DateTimeOffset.UtcNow).DayOfWeek.ToString(),
        ["Notifications:Recipients:0"] = "mmch-skartace@example.invalid",
    };
}

/// <summary>SMTP server nedostupný (port 1 na loopbacku – spojení odmítnuto).</summary>
public class SmtpDownAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Smtp:Mode"] = "Smtp", ["Smtp:Host"] = "127.0.0.1", ["Smtp:Port"] = "1", ["Smtp:Security"] = "None",
        ["Notifications:Recipients:0"] = "mmch-avizo@example.invalid",
    };
}

/// <summary>Produkční nastavení cookies (Secure) – klient komunikuje přes https.</summary>
public class SecureCookieAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings =>
        new Dictionary<string, string?> { ["Security:RequireHttpsCookies"] = "true" };
}

/// <summary>Nízký limit pokusů o přihlášení (S2).</summary>
public class LoginLimitAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Security:LoginAttemptsPerWindow"] = "3",
        ["Security:LoginWindowSeconds"] = "60",
    };
}

/// <summary>Nízký limit zápisů odepřených přístupů do auditu (N7).</summary>
public class DeniedAuditLimitAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Security:AccessDeniedAuditPerMinute"] = "3",
    };
}

/// <summary>Ručně posouvané hodiny pro testy časových limitů (relace).</summary>
public class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Aplikace s ručně posouvanými hodinami (cookie, security stamp i absolutní limit relace).</summary>
public class ClockAppFactory : AppFactory
{
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        Microsoft.AspNetCore.TestHost.WebHostBuilderExtensions.ConfigureTestServices(builder, s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
        });
    }
}

/// <summary>
/// Podvržený disk (S4): kapacita <see cref="Bytes"/> minus velikost souborů v úložišti (videa i dočasné soubory),
/// takže zapsaná data volné místo opravdu ubírají. <see cref="Delay"/> rozšíří okno pro souběh.
/// </summary>
public class FakeFreeSpace(string storageRoot) : PcrMmch.Web.Services.IFreeSpaceProbe
{
    public long Bytes { get; set; } = 100L * 1024 * 1024;
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public long UsedBytes() => Directory.Exists(storageRoot)
        ? Directory.EnumerateFiles(storageRoot, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
        : 0;

    public long AvailableBytes(string path)
    {
        var free = Bytes - UsedBytes();
        if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
        return free;
    }
}

/// <summary>Volné místo 100 MB (podvržené), rezerva 10 MB.</summary>
public class FreeSpaceAppFactory : AppFactory
{
    public FakeFreeSpace FreeSpace { get; }
    public FreeSpaceAppFactory() => FreeSpace = new FakeFreeSpace(StorageRoot);
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Storage:MinFreeSpaceMb"] = "10" };

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        Microsoft.AspNetCore.TestHost.WebHostBuilderExtensions.ConfigureTestServices(builder, s =>
        {
            s.RemoveAll<PcrMmch.Web.Services.IFreeSpaceProbe>();
            s.AddSingleton<PcrMmch.Web.Services.IFreeSpaceProbe>(FreeSpace);
        });
    }
}

/// <summary>Nastavení příjemci bezpečnostních avíz (S1).</summary>
public class SecurityNoticeAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Notifications:SecurityRecipients:0"] = "vedouci-mmch@example.invalid; bezpecnost@example.invalid",
    };
}

/// <summary>
/// N2: migrate běží pod vlastníkem schématu (ConnectionStrings:Owner), aplikace pod samostatnou rolí bez vlastnictví.
/// Role je na úrovni clusteru, proto má unikátní jméno a po testech se smaže.
/// </summary>
public class SeparateDbRoleAppFactory : AppFactory
{
    public string AppRole { get; } = "t_app_" + Guid.NewGuid().ToString("N")[..12];
    public string AppRolePassword { get; } = "Test-" + Guid.NewGuid().ToString("N");

    public string AppConnectionString => new Npgsql.NpgsqlConnectionStringBuilder(Db.ConnectionString)
        { Username = AppRole, Password = AppRolePassword }.ToString();

    public string ShredRole { get; } = "t_shred_" + Guid.NewGuid().ToString("N")[..12];
    public string ShredRolePassword { get; } = "Test-" + Guid.NewGuid().ToString("N");

    public string ShredConnectionString => new Npgsql.NpgsqlConnectionStringBuilder(Db.ConnectionString)
        { Username = ShredRole, Password = ShredRolePassword }.ToString();

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("ConnectionStrings:Owner", Db.ConnectionString);
        builder.UseSetting("ConnectionStrings:Default", AppConnectionString);
        builder.UseSetting("Database:AppRole", AppRole);
        builder.UseSetting("Database:AppRolePassword", AppRolePassword);
        builder.UseSetting("Database:ShredRole", ShredRole);
        builder.UseSetting("Database:ShredRolePassword", ShredRolePassword);
        builder.UseSetting("Shred:Enabled", "true");
    }

    protected override async Task AfterDropAsync()
    {
        Npgsql.NpgsqlConnection.ClearAllPools();
        await Db.AdminExecuteAsync($"DROP ROLE IF EXISTS \"{AppRole}\"");
        await Db.AdminExecuteAsync($"DROP ROLE IF EXISTS \"{ShredRole}\"");
    }
}


/// <summary>Malý limit exportu a tisku auditu (ověření upozornění a zkrácení).</summary>
public class AuditExportLimitAppFactory : AppFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Audit:ExportMaxRows"] = "5",
    };
}
